using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using MercaNova.Api.Checkout;
using MercaNova.Api.Common;
using static MercaNova.Tests.Integration.ShopApi;

namespace MercaNova.Tests.Integration;

/// <summary>
/// Preview y confirmación de la compra (RF-10 a RF-16, D13): la orden solo sale de un preview vigente,
/// sin usar, confirmado explícitamente y sin cambios de carrito, precio o stock; y descuenta stock.
/// </summary>
public partial class CheckoutEndpointsTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"^MN-\d{6,}$")]
    private static partial Regex OrderNumberPattern();

    // ---------- Preview ----------

    [Fact]
    public async Task Preview_EmptyCart_Returns409CartEmpty()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.PreviewAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.CartEmpty, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task Preview_InvalidCustomerData_Returns422WithFieldErrors()
    {
        using var shop = new ShopApi(fixture);
        var body = new
        {
            customer = new { fullName = "A", email = "no-es-un-email", phone = "12" },
            fulfillment = new { method = "SHIPPING" },
        };

        var response = await shop.PreviewAsync(body);
        var problem = await response.Content.ReadFromJsonAsync<ProblemWithErrors>(Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, problem!.Code);
        Assert.Equal(
            ["customer.email", "customer.fullName", "customer.phone", "fulfillment.shippingAddress.street"],
            problem.Errors.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Preview_UnknownPickupWarehouse_Returns422()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.PreviewAsync(PickupRequest("WH-NOPE"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task Preview_Shipping_ReturnsTotalsAndExpiryAndDoesNotTouchStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0002", (Centro, 5));
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0003", (Este, 5));
        await ShopDb.SetPriceAsync(fixture, "MN-LAP-0002", 1000.50m);
        await ShopDb.SetPriceAsync(fixture, "MN-LAP-0003", 20.25m);
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-LAP-0002", 2);
        await shop.AddItemAsync("MN-LAP-0003", 3);
        var before = DateTime.UtcNow;

        var preview = await ReadAsync<CheckoutPreviewDto>(await shop.PreviewAsync());

        Assert.True(preview.CanConfirm);
        Assert.Equal(2061.75m, preview.Subtotal);
        Assert.Equal(0m, preview.ShippingCost);
        Assert.Equal(2061.75m, preview.Total);
        Assert.Equal("SHIPPING", preview.Fulfillment.Method);
        Assert.Equal(CheckoutPreviewDto.SimulatedPaymentNote, preview.PaymentNote);
        Assert.InRange(preview.ExpiresAt, before.AddMinutes(9), before.AddMinutes(11));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-LAP-0002"));
    }

    [Fact]
    public async Task Preview_PickupAtWarehouseWithoutEnoughStock_CannotConfirmAndListsAlternatives()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0004", (Centro, 1), (Este, 3), (Colonia, 2));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-LAP-0004", 2);

        var preview = await ReadAsync<CheckoutPreviewDto>(await shop.PreviewAsync(PickupRequest(Centro)));

        Assert.False(preview.CanConfirm);
        var line = Assert.Single(preview.Lines);
        Assert.Equal(LineIssues.InsufficientStockAtWarehouse, line.Issue);
        Assert.Equal([Colonia, Este], line.PickupAlternatives.Select(w => w.WarehouseId));
    }

    // ---------- Orden: camino feliz ----------

    [Fact]
    public async Task CreateOrder_ShippingFromOneWarehouse_CreatesOrderDiscountsStockAndEmptiesCart()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0005", (Centro, 2), (Este, 6));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-LAP-0005", 3));

        var response = await shop.ConfirmAsync(preview.PreviewId);
        var order = await ReadAsync<OrderDto>(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Matches(OrderNumberPattern(), order.OrderNumber);
        Assert.Equal($"/api/orders/{order.OrderNumber}", response.Headers.Location?.OriginalString);
        Assert.Equal(Api.Checkout.Order.StatusConfirmed, order.Status);
        Assert.Equal(preview.Total, order.Total);
        Assert.Equal(3, order.ItemCount);
        var item = Assert.Single(order.Items);
        Assert.Equal([new OrderAllocationDto(Este, "MercaNova Este", 3)], item.Allocations);

        var stock = await ShopDb.GetStockAsync(fixture, "MN-LAP-0005");
        Assert.Equal((3, 0, 3), (stock[Este].OnHand, stock[Este].Reserved, stock[Este].Available));
        Assert.Equal(2, stock[Centro].Available);
        Assert.Empty((await shop.GetCartAsync()).Lines);
    }

    [Fact]
    public async Task CreateOrder_ShippingAboveAnySingleWarehouse_SplitsAcrossWarehouses()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0006", (Centro, 2), (Este, 3), (Colonia, 1));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-LAP-0006", 6));

        var order = await ReadAsync<OrderDto>(await shop.ConfirmAsync(preview.PreviewId));

        Assert.Equal(
            [(Colonia, 1), (Centro, 2), (Este, 3)],
            Assert.Single(order.Items).Allocations.Select(a => (a.WarehouseId, a.Quantity)).OrderBy(a => a.Quantity));
        Assert.Equal(0, await ShopDb.TotalAvailableAsync(fixture, "MN-LAP-0006"));
        var stock = await ShopDb.GetStockAsync(fixture, "MN-LAP-0006");
        Assert.All([Centro, Este, Colonia], w => Assert.Equal("Out of stock", stock[w].Status));
    }

    [Fact]
    public async Task CreateOrder_Pickup_TakesEverythingFromTheChosenWarehouse()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0007", (Centro, 2), (Este, 9));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(PickupRequest(Centro), ("MN-LAP-0007", 2));

        var order = await ReadAsync<OrderDto>(await shop.ConfirmAsync(preview.PreviewId));

        Assert.Equal("PICKUP", order.FulfillmentMethod);
        Assert.Equal(Centro, order.Fulfillment.PickupWarehouseId);
        Assert.Equal([(Centro, 2)], Assert.Single(order.Items).Allocations.Select(a => (a.WarehouseId, a.Quantity)));
        var stock = await ShopDb.GetStockAsync(fixture, "MN-LAP-0007");
        Assert.Equal((0, 9), (stock[Centro].Available, stock[Este].Available));
    }

    [Fact]
    public async Task CreateOrder_PriceChangesAfterwards_OrderKeepsThePriceSnapshot()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0008", (Centro, 5));
        await ShopDb.SetPriceAsync(fixture, "MN-LAP-0008", 300m);
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-LAP-0008", 1));
        var created = await ReadAsync<OrderDto>(await shop.ConfirmAsync(preview.PreviewId));
        await ShopDb.SetPriceAsync(fixture, "MN-LAP-0008", 350m);

        var order = await ReadAsync<OrderDto>(await shop.SendAsync(HttpMethod.Get, $"/api/orders/{created.OrderNumber}"));

        Assert.Equal(300m, Assert.Single(order.Items).UnitPrice);
        Assert.Equal(300m, order.Total);
    }

    [Fact]
    public async Task GetOrders_AfterTwoPurchases_ListsThemNewestFirstOnlyForTheSession()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0009", (Centro, 10));
        using var shop = new ShopApi(fixture);
        using var other = new ShopApi(fixture);
        var first = await ReadAsync<OrderDto>(await shop.ConfirmAsync((await shop.PrepareAsync(null, ("MN-LAP-0009", 1))).PreviewId));
        var second = await ReadAsync<OrderDto>(await shop.ConfirmAsync((await shop.PrepareAsync(null, ("MN-LAP-0009", 2))).PreviewId));

        var orders = await ReadAsync<List<OrderSummaryDto>>(await shop.SendAsync(HttpMethod.Get, "/api/orders"));
        var othersOrders = await ReadAsync<List<OrderSummaryDto>>(await other.SendAsync(HttpMethod.Get, "/api/orders"));
        var othersDetail = await other.SendAsync(HttpMethod.Get, $"/api/orders/{first.OrderNumber}");

        Assert.Equal([second.OrderNumber, first.OrderNumber], orders.Select(o => o.OrderNumber));
        Assert.Equal([2, 1], orders.Select(o => o.ItemCount));
        Assert.Empty(othersOrders);
        Assert.Equal(HttpStatusCode.NotFound, othersDetail.StatusCode);
        Assert.Equal(ErrorCodes.OrderNotFound, await ReadCodeAsync(othersDetail));
    }

    // ---------- Orden: confirmación e idempotencia ----------

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task CreateOrder_WithoutExplicitConfirm_Returns400ConfirmationRequiredAndKeepsStock(bool? confirm)
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0001", (Centro, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0001", 2));

        var response = await shop.ConfirmAsync(preview.PreviewId, confirm: confirm);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.ConfirmationRequired, await ReadCodeAsync(response));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0001"));
        await shop.SendAsync(HttpMethod.Delete, "/api/cart");
    }

    [Fact]
    public async Task CreateOrder_WithoutIdempotencyKey_Returns400ValidationError()
    {
        using var shop = new ShopApi(fixture);
        var request = shop.Request(HttpMethod.Post, "/api/orders", new { previewId = Guid.NewGuid(), confirm = true });

        var response = await shop.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task CreateOrder_UnknownPreview_Returns404PreviewNotFound()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.ConfirmAsync(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ErrorCodes.PreviewNotFound, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task CreateOrder_PreviewOfAnotherSession_Returns404AndKeepsStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0002", (Centro, 5));
        using var owner = new ShopApi(fixture);
        using var attacker = new ShopApi(fixture);
        var preview = await owner.PrepareAsync(null, ("MN-KBD-0002", 1));

        var response = await attacker.ConfirmAsync(preview.PreviewId);

        Assert.Equal(ErrorCodes.PreviewNotFound, await ReadCodeAsync(response));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0002"));
    }

    [Fact]
    public async Task CreateOrder_RepeatedIdempotencyKey_ReturnsTheSameOrderAndDiscountsStockOnce()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0003", (Centro, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0003", 2));
        var key = Guid.NewGuid();

        var first = await shop.ConfirmAsync(preview.PreviewId, key);
        var retry = await shop.ConfirmAsync(preview.PreviewId, key);

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal((await ReadAsync<OrderDto>(first)).OrderNumber, (await ReadAsync<OrderDto>(retry)).OrderNumber);
        Assert.Equal(3, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0003"));
        Assert.Equal(1, await ShopDb.CountAsync(fixture, "SELECT count(*) FROM orders WHERE idempotency_key = @p", key));
    }

    [Fact]
    public async Task CreateOrder_UsedPreviewWithNewKey_Returns409PreviewUsed()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0004", (Centro, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0004", 1));
        await shop.ConfirmAsync(preview.PreviewId);

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.PreviewUsed, await ReadCodeAsync(response));
        Assert.Equal(4, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0004"));
    }

    // ---------- Orden: cambios entre el preview y la confirmación (todos dejan el stock igual) ----------

    [Fact]
    public async Task CreateOrder_ExpiredPreview_Returns409PreviewExpiredAndKeepsStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0005", (Centro, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0005", 1));
        await ShopDb.ExpirePreviewAsync(fixture, preview.PreviewId);

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(ErrorCodes.PreviewExpired, await ReadCodeAsync(response));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0005"));
        Assert.Single((await shop.GetCartAsync()).Lines);
    }

    [Fact]
    public async Task CreateOrder_PriceChangedSincePreview_Returns409PriceChangedAndKeepsStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0006", (Centro, 5));
        await ShopDb.SetPriceAsync(fixture, "MN-KBD-0006", 50m);
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0006", 1));
        await ShopDb.SetPriceAsync(fixture, "MN-KBD-0006", 55m);

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.PriceChanged, await ReadCodeAsync(response));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0006"));
    }

    [Fact]
    public async Task CreateOrder_CartChangedSincePreview_Returns409CartChanged()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0007", (Centro, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0007", 1));
        await shop.AddItemAsync("MN-KBD-0007", 1);

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(ErrorCodes.CartChanged, await ReadCodeAsync(response));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0007"));
    }

    [Fact]
    public async Task CreateOrder_StockSoldOutSincePreview_Returns409InsufficientStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0008", (Centro, 2));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0008", 2));
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0008", (Centro, 1));

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(ErrorCodes.InsufficientStock, await ReadCodeAsync(response));
        Assert.Equal(1, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0008"));
    }

    [Fact]
    public async Task CreateOrder_PickupWarehouseRanOutSincePreview_Returns409InsufficientStockAtWarehouse()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0009", (Centro, 2), (Este, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(PickupRequest(Centro), ("MN-KBD-0009", 2));
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0009", (Centro, 1), (Este, 5));

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(ErrorCodes.InsufficientStockAtWarehouse, await ReadCodeAsync(response));
        Assert.Equal(6, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0009"));
    }

    [Fact]
    public async Task CreateOrder_ProductInactiveSincePreview_Returns409ProductInactive()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0010", (Centro, 5));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-KBD-0010", 1));
        await ShopDb.SetActiveAsync(fixture, "MN-KBD-0010", false);

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.Equal(ErrorCodes.ProductInactive, await ReadCodeAsync(response));
        Assert.Equal(5, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0010"));
    }

    [Fact]
    public async Task CreateOrder_PreviewThatCouldNotBeConfirmed_Returns409EvenIfStockCameBack()
    {
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0012", (Centro, 1), (Este, 5));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-KBD-0012", 2);
        var preview = await ReadAsync<CheckoutPreviewDto>(await shop.PreviewAsync(PickupRequest(Centro)));
        await ShopDb.SetStockAsync(fixture, "MN-KBD-0012", (Centro, 5), (Este, 5));

        var response = await shop.ConfirmAsync(preview.PreviewId);

        Assert.False(preview.CanConfirm);
        Assert.Equal(ErrorCodes.PreviewNotConfirmable, await ReadCodeAsync(response));
        Assert.Equal(10, await ShopDb.TotalAvailableAsync(fixture, "MN-KBD-0012"));
    }

    private sealed record ProblemWithErrors(string Code, Dictionary<string, string[]> Errors);
}
