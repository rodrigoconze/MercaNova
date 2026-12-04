using System.Net;
using MercaNova.Api.Checkout;
using MercaNova.Api.Common;
using static MercaNova.Tests.Integration.ShopApi;

namespace MercaNova.Tests.Integration;

/// <summary>
/// Compras simultáneas (RF-10, RF-15, regla 2): la orden y el descuento de stock van en una transacción
/// que bloquea el inventario en orden (product_id, warehouse_id). Nunca se vende de más ni queda stock negativo.
/// </summary>
public class OrderConcurrencyTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    [Fact]
    public async Task CreateOrder_TenParallelBuyersOfTheLastUnit_ExactlyOneSucceedsAndStockEndsAtZero()
    {
        await ShopDb.SetStockAsync(fixture, "MN-SSD-0001", (Colonia, 1));
        var buyers = Enumerable.Range(0, 10).Select(_ => new ShopApi(fixture)).ToList();
        try
        {
            var previews = new List<CheckoutPreviewDto>();
            foreach (var buyer in buyers)
            {
                previews.Add(await buyer.PrepareAsync(null, ("MN-SSD-0001", 1)));
            }

            var responses = await Task.WhenAll(buyers.Select((b, i) => b.ConfirmAsync(previews[i].PreviewId)));

            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            var rejected = responses.Where(r => r.StatusCode != HttpStatusCode.Created).ToList();
            Assert.Equal(9, rejected.Count);
            Assert.All(rejected, r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
            foreach (var response in rejected)
            {
                Assert.Equal(ErrorCodes.InsufficientStock, await ReadCodeAsync(response));
            }

            var stock = (await ShopDb.GetStockAsync(fixture, "MN-SSD-0001"))[Colonia];
            Assert.Equal((0, 0, 0, "Out of stock"), stock);
            Assert.Equal(1, await ShopDb.CountAsync(fixture, "SELECT count(*) FROM order_items WHERE product_id = @p", "MN-SSD-0001"));
        }
        finally
        {
            buyers.ForEach(b => b.Dispose());
        }
    }

    [Fact]
    public async Task CreateOrder_ParallelBuyersOfTwoProductsInOppositeOrder_AllSucceedWithoutDeadlock()
    {
        // Cada comprador agrega A y B en distinto orden: sin el bloqueo ordenado, dos transacciones
        // podrían esperar una a la otra (deadlock). Hay stock para todos.
        await ShopDb.SetStockAsync(fixture, "MN-SSD-0002", (Centro, 10), (Este, 10));
        await ShopDb.SetStockAsync(fixture, "MN-SSD-0003", (Centro, 10), (Este, 10));
        var buyers = Enumerable.Range(0, 10).Select(_ => new ShopApi(fixture)).ToList();
        try
        {
            var previews = new List<CheckoutPreviewDto>();
            for (var i = 0; i < buyers.Count; i++)
            {
                previews.Add(i % 2 == 0
                    ? await buyers[i].PrepareAsync(null, ("MN-SSD-0002", 1), ("MN-SSD-0003", 1))
                    : await buyers[i].PrepareAsync(null, ("MN-SSD-0003", 1), ("MN-SSD-0002", 1)));
            }

            var responses = await Task.WhenAll(buyers.Select((b, i) => b.ConfirmAsync(previews[i].PreviewId)));

            Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
            Assert.Equal(10, await ShopDb.TotalAvailableAsync(fixture, "MN-SSD-0002"));
            Assert.Equal(10, await ShopDb.TotalAvailableAsync(fixture, "MN-SSD-0003"));
        }
        finally
        {
            buyers.ForEach(b => b.Dispose());
        }
    }

    [Fact]
    public async Task CreateOrder_SamePreviewConfirmedInParallelWithDifferentKeys_OnlyOneOrder()
    {
        await ShopDb.SetStockAsync(fixture, "MN-SSD-0005", (Centro, 10));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-SSD-0005", 2));

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => shop.ConfirmAsync(preview.PreviewId)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        foreach (var response in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            Assert.Equal(ErrorCodes.PreviewUsed, await ReadCodeAsync(response));
        }

        Assert.Equal(8, await ShopDb.TotalAvailableAsync(fixture, "MN-SSD-0005"));
    }

    [Fact]
    public async Task CreateOrder_SameIdempotencyKeyInParallel_AllGetTheSameOrder()
    {
        await ShopDb.SetStockAsync(fixture, "MN-SSD-0006", (Centro, 10));
        using var shop = new ShopApi(fixture);
        var preview = await shop.PrepareAsync(null, ("MN-SSD-0006", 2));
        var key = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => shop.ConfirmAsync(preview.PreviewId, key)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var numbers = new HashSet<string>();
        foreach (var response in responses)
        {
            numbers.Add((await ReadAsync<OrderDto>(response)).OrderNumber);
        }

        Assert.Single(numbers);
        Assert.Equal(8, await ShopDb.TotalAvailableAsync(fixture, "MN-SSD-0006"));
    }
}
