using System.Net;
using System.Text;
using MercaNova.Api.Catalog;
using MercaNova.Api.Checkout;
using MercaNova.Api.Common;
using static MercaNova.Tests.Integration.ShopApi;

namespace MercaNova.Tests.Integration;

/// <summary>Carrito (RF-09, RF-10): cantidades 1 a 10, stock actual, precios actuales y productos inactivos.</summary>
public class CartEndpointsTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetCart_NewSession_ReturnsEmptyCart()
    {
        using var shop = new ShopApi(fixture);

        var cart = await shop.GetCartAsync();

        Assert.Empty(cart.Lines);
        Assert.Equal(0, cart.ItemCount);
        Assert.Equal(0m, cart.Subtotal);
        Assert.Equal("USD", cart.Currency);
    }

    [Fact]
    public async Task AddItem_ActiveProductWithStock_ReturnsLineWithCurrentPriceAndStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0001", (Centro, 4), (Este, 3));
        await ShopDb.SetPriceAsync(fixture, "MN-MON-0001", 199.99m);
        using var shop = new ShopApi(fixture);

        var cart = await ReadAsync<Api.Cart.CartDto>(await shop.AddItemAsync("MN-MON-0001", 2));

        var line = Assert.Single(cart.Lines);
        Assert.Equal("MN-MON-0001", line.Product.ProductId);
        Assert.Equal(199.99m, line.UnitPrice);
        Assert.Equal(399.98m, line.LineTotal);
        Assert.Equal(new AvailabilityDto(7, AvailabilityDto.InStock), line.Product.Availability);
        Assert.Null(line.Issue);
        Assert.Equal(2, cart.ItemCount);
        Assert.Equal(399.98m, cart.Subtotal);
    }

    [Fact]
    public async Task AddItem_SameProductTwice_SumsTheQuantity()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0002", (Centro, 10));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0002", 2);

        var cart = await ReadAsync<Api.Cart.CartDto>(await shop.AddItemAsync("MN-MON-0002", 3));

        Assert.Equal(5, Assert.Single(cart.Lines).Quantity);
    }

    [Fact]
    public async Task AddItem_QuantityEqualToStock_Succeeds()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0003", (Centro, 2), (Colonia, 1));
        using var shop = new ShopApi(fixture);

        var response = await shop.AddItemAsync("MN-MON-0003", 3);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AddItem_QuantityAboveStock_Returns409InsufficientStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0004", (Centro, 2), (Colonia, 1));
        using var shop = new ShopApi(fixture);

        var response = await shop.AddItemAsync("MN-MON-0004", 4);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.InsufficientStock, await ReadCodeAsync(response));
        Assert.Empty((await shop.GetCartAsync()).Lines);
    }

    [Fact]
    public async Task AddItem_SumWithExistingAboveStock_Returns409AndKeepsTheLine()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0005", (Centro, 3));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0005", 2);

        var response = await shop.AddItemAsync("MN-MON-0005", 2);

        Assert.Equal(ErrorCodes.InsufficientStock, await ReadCodeAsync(response));
        Assert.Equal(2, Assert.Single((await shop.GetCartAsync()).Lines).Quantity);
    }

    [Fact]
    public async Task AddItem_ActiveProductWithoutStock_Returns409OutOfStock()
    {
        // MN-HDP-0016: activo y sin stock en el dataset.
        using var shop = new ShopApi(fixture);

        var response = await shop.AddItemAsync("MN-HDP-0016", 1);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.OutOfStock, await ReadCodeAsync(response));
    }

    [Theory]
    [InlineData("MN-HDP-0013")] // inactivo con stock: responde como si no existiera (regla 5)
    [InlineData("MN-NOPE-0001")]
    public async Task AddItem_InactiveOrUnknownProduct_Returns404ProductNotFound(string productId)
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.AddItemAsync(productId, 1);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ErrorCodes.ProductNotFound, await ReadCodeAsync(response));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(-1)]
    public async Task AddItem_QuantityOutOfRange_Returns422ValidationError(int quantity)
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.AddItemAsync("MN-MON-0006", quantity);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task AddItem_SumAboveTenUnits_Returns422ValidationError()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0007", (Centro, 50));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0007", 8);

        var response = await shop.AddItemAsync("MN-MON-0007", 3);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task AddItem_MalformedJson_Returns400ValidationError()
    {
        using var shop = new ShopApi(fixture);
        var request = shop.Request(HttpMethod.Post, "/api/cart/items");
        request.Content = new StringContent("{\"productId\": \"MN-MON-0001\", \"quantity\": \"dos\"}", Encoding.UTF8, "application/json");

        var response = await shop.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task UpdateItem_ValidQuantity_ReplacesTheQuantity()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0008", (Centro, 10));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0008", 5);

        var cart = await ReadAsync<Api.Cart.CartDto>(
            await shop.SendAsync(HttpMethod.Patch, "/api/cart/items/MN-MON-0008", new { quantity = 2 }));

        Assert.Equal(2, Assert.Single(cart.Lines).Quantity);
    }

    [Fact]
    public async Task UpdateItem_QuantityAboveStock_Returns409InsufficientStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0009", (Centro, 3));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0009", 1);

        var response = await shop.SendAsync(HttpMethod.Patch, "/api/cart/items/MN-MON-0009", new { quantity = 4 });

        Assert.Equal(ErrorCodes.InsufficientStock, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task UpdateItem_ProductNotInCart_Returns404CartItemNotFound()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Patch, "/api/cart/items/MN-MON-0010", new { quantity = 1 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ErrorCodes.CartItemNotFound, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task RemoveItem_ExistingLine_RemovesIt()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0011", (Centro, 5));
        await ShopDb.SetStockAsync(fixture, "MN-MON-0012", (Centro, 5));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0011", 1);
        await shop.AddItemAsync("MN-MON-0012", 1);

        var cart = await ReadAsync<Api.Cart.CartDto>(await shop.SendAsync(HttpMethod.Delete, "/api/cart/items/MN-MON-0011"));

        Assert.Equal("MN-MON-0012", Assert.Single(cart.Lines).Product.ProductId);
    }

    [Fact]
    public async Task RemoveItem_ProductNotInCart_Returns404CartItemNotFound()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Delete, "/api/cart/items/MN-MON-0011");

        Assert.Equal(ErrorCodes.CartItemNotFound, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task ClearCart_WithLines_EmptiesIt()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0013", (Centro, 5));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0013", 2);

        var response = await shop.SendAsync(HttpMethod.Delete, "/api/cart");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await shop.GetCartAsync()).Lines);
    }

    [Fact]
    public async Task GetCart_OtherSession_DoesNotSeeTheLines()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0014", (Centro, 5));
        using var owner = new ShopApi(fixture);
        using var other = new ShopApi(fixture);
        await owner.AddItemAsync("MN-MON-0014", 1);

        var cart = await other.GetCartAsync();

        Assert.Empty(cart.Lines);
    }

    [Fact]
    public async Task GetCart_ProductBecameInactive_KeepsLineWithProductInactiveIssueAndAllowsRemoving()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0015", (Centro, 5));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0015", 1);
        await ShopDb.SetActiveAsync(fixture, "MN-MON-0015", false);

        var cart = await shop.GetCartAsync();
        var removed = await shop.SendAsync(HttpMethod.Delete, "/api/cart/items/MN-MON-0015");

        Assert.Equal(LineIssues.ProductInactive, Assert.Single(cart.Lines).Issue);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
    }

    [Fact]
    public async Task GetCart_StockDroppedBelowQuantity_FlagsInsufficientStock()
    {
        await ShopDb.SetStockAsync(fixture, "MN-MON-0016", (Centro, 5));
        using var shop = new ShopApi(fixture);
        await shop.AddItemAsync("MN-MON-0016", 4);
        await ShopDb.SetStockAsync(fixture, "MN-MON-0016", (Centro, 2));

        var line = Assert.Single((await shop.GetCartAsync()).Lines);

        Assert.Equal(LineIssues.InsufficientStock, line.Issue);
        Assert.Equal(new AvailabilityDto(2, AvailabilityDto.LowStock), line.Product.Availability);
    }

    [Fact]
    public async Task AddItem_ParallelAddsInANewSession_CreatesOneCartWithTheSum()
    {
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0001", (Centro, 10));
        using var shop = new ShopApi(fixture);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => shop.AddItemAsync("MN-LAP-0001", 2)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(10, Assert.Single((await shop.GetCartAsync()).Lines).Quantity);
    }
}
