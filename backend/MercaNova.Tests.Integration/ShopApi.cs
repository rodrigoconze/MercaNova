using System.Net.Http.Json;
using System.Text.Json;
using MercaNova.Api.Cart;
using MercaNova.Api.Checkout;
using MercaNova.Api.Common;
using Npgsql;

namespace MercaNova.Tests.Integration;

/// <summary>
/// Cliente HTTP de una sesión y helpers de estado para los tests del carrito y el checkout.
/// El stock y los precios se fijan en cada test, así no dependen de los valores del dataset.
/// </summary>
internal sealed class ShopApi(ImportedDatabaseFixture fixture) : IDisposable
{
    public const string Centro = "WH-MVD-CEN";
    public const string Este = "WH-MVD-EST";
    public const string Canelones = "WH-CAN-001";
    public const string Colonia = "WH-COL-001";
    public const string Maldonado = "WH-MAL-001";
    public static readonly string[] Warehouses = [Canelones, Colonia, Maldonado, Centro, Este];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public Guid SessionId { get; } = Guid.NewGuid();

    public HttpClient Client { get; } = CreateClient(fixture);

    private static HttpClient CreateClient(ImportedDatabaseFixture fixture)
    {
        fixture.SkipIfUnavailable();
        return fixture.Factory.CreateClient();
    }

    public HttpRequestMessage Request(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add(Session.HeaderName, SessionId.ToString());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null) =>
        Client.SendAsync(Request(method, url, body), Ct);

    public Task<HttpResponseMessage> AddItemAsync(string productId, int quantity) =>
        SendAsync(HttpMethod.Post, "/api/cart/items", new { productId, quantity });

    public async Task<CartDto> GetCartAsync() =>
        await ReadAsync<CartDto>(await SendAsync(HttpMethod.Get, "/api/cart"));

    public static object ShippingRequest() => new
    {
        customer = new { fullName = "Ana Pérez", email = "ana@example.com", phone = "099 123 456" },
        fulfillment = new { method = "SHIPPING", shippingAddress = new { street = "Av. 18 de Julio 1234", city = "Montevideo" } },
    };

    public static object PickupRequest(string warehouseId) => new
    {
        customer = new { fullName = "Ana Pérez", email = "ana@example.com", phone = "099 123 456" },
        fulfillment = new { method = "PICKUP", pickupWarehouseId = warehouseId },
    };

    public Task<HttpResponseMessage> PreviewAsync(object? body = null) =>
        SendAsync(HttpMethod.Post, "/api/checkout/preview", body ?? ShippingRequest());

    /// <summary>Carrito con las líneas dadas y un preview de envío (o retiro) que se puede confirmar.</summary>
    public async Task<CheckoutPreviewDto> PrepareAsync(object? checkout, params (string ProductId, int Quantity)[] lines)
    {
        foreach (var (productId, quantity) in lines)
        {
            var added = await AddItemAsync(productId, quantity);
            Assert.True(added.IsSuccessStatusCode, $"No se pudo agregar {productId}: {await added.Content.ReadAsStringAsync(Ct)}");
        }

        var preview = await ReadAsync<CheckoutPreviewDto>(await PreviewAsync(checkout));
        Assert.True(preview.CanConfirm, "El preview de la preparación debería poder confirmarse.");
        return preview;
    }

    public Task<HttpResponseMessage> ConfirmAsync(Guid previewId, Guid? idempotencyKey = null, bool? confirm = true)
    {
        var request = Request(HttpMethod.Post, "/api/orders", new { previewId, confirm });
        request.Headers.Add(OrderHeaders.IdempotencyKey, (idempotencyKey ?? Guid.NewGuid()).ToString());
        return Client.SendAsync(request, Ct);
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    }

    /// <summary>Lee el ProblemDetails y devuelve su code.</summary>
    public static async Task<string?> ReadCodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return problem.RootElement.GetProperty("code").GetString();
    }

    public void Dispose() => Client.Dispose();
}

/// <summary>Acceso directo a la base del fixture para fijar y verificar estado.</summary>
internal static class ShopDb
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Deja el producto con exactamente ese stock vendible por depósito (los no indicados, en 0) y sin reservas.</summary>
    public static async Task SetStockAsync(ImportedDatabaseFixture fixture, string productId, params (string WarehouseId, int Available)[] stock)
    {
        await using var connection = await OpenAsync(fixture);
        await using (var reset = new NpgsqlCommand(
                         "UPDATE inventory SET on_hand_qty = 0, reserved_qty = 0, available_qty = 0 WHERE product_id = @p", connection))
        {
            reset.Parameters.AddWithValue("p", productId);
            await reset.ExecuteNonQueryAsync(Ct);
        }

        foreach (var (warehouseId, available) in stock)
        {
            await using var update = new NpgsqlCommand(
                "UPDATE inventory SET on_hand_qty = @q, available_qty = @q WHERE product_id = @p AND warehouse_id = @w", connection);
            update.Parameters.AddWithValue("q", available);
            update.Parameters.AddWithValue("p", productId);
            update.Parameters.AddWithValue("w", warehouseId);
            Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
        }
    }

    public static async Task<Dictionary<string, (int OnHand, int Reserved, int Available, string Status)>> GetStockAsync(
        ImportedDatabaseFixture fixture, string productId)
    {
        await using var connection = await OpenAsync(fixture);
        await using var command = new NpgsqlCommand(
            "SELECT warehouse_id, on_hand_qty, reserved_qty, available_qty, status FROM inventory WHERE product_id = @p", connection);
        command.Parameters.AddWithValue("p", productId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var result = new Dictionary<string, (int, int, int, string)>();
        while (await reader.ReadAsync(Ct))
        {
            result[reader.GetString(0)] = (reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetString(4));
        }

        return result;
    }

    public static async Task<int> TotalAvailableAsync(ImportedDatabaseFixture fixture, string productId) =>
        (await GetStockAsync(fixture, productId)).Values.Sum(s => s.Available);

    public static Task SetPriceAsync(ImportedDatabaseFixture fixture, string productId, decimal currentPrice) =>
        ExecuteAsync(fixture, "UPDATE prices SET current_price = @v, list_price = GREATEST(list_price, @v) WHERE product_id = @p", productId, currentPrice);

    public static Task SetActiveAsync(ImportedDatabaseFixture fixture, string productId, bool active) =>
        ExecuteAsync(fixture, "UPDATE products SET active = @v WHERE product_id = @p", productId, active);

    public static Task ExpirePreviewAsync(ImportedDatabaseFixture fixture, Guid previewId) =>
        ExecuteAsync(fixture, "UPDATE checkout_previews SET expires_at = now() - interval '1 second' WHERE preview_id = @p", previewId, null);

    public static async Task<long> CountAsync(ImportedDatabaseFixture fixture, string sql, object parameter)
    {
        await using var connection = await OpenAsync(fixture);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("p", parameter);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(ImportedDatabaseFixture fixture, string sql, object key, object? value)
    {
        await using var connection = await OpenAsync(fixture);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("p", key);
        if (value is not null)
        {
            command.Parameters.AddWithValue("v", value);
        }

        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static async Task<NpgsqlConnection> OpenAsync(ImportedDatabaseFixture fixture)
    {
        fixture.SkipIfUnavailable();
        var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }
}
