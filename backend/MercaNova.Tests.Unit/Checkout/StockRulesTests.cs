using MercaNova.Api.Checkout;

namespace MercaNova.Tests.Unit.Checkout;

/// <summary>Asignación de depósitos y problemas por línea (D13, RF-10, RF-15).</summary>
public class StockRulesTests
{
    private static WarehouseStock Stock(string id, int available, bool shipping = true, bool pickup = true) =>
        new(id, available, shipping, pickup);

    [Fact]
    public void AllocateShipping_OneWarehouseCovers_UsesOnlyTheOneWithMostStock()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 3), Stock("WH-B", 8), Stock("WH-C", 5)];

        var allocations = StockRules.AllocateShipping(4, stocks);

        Assert.Equal([new Allocation("WH-B", 4)], allocations);
    }

    [Fact]
    public void AllocateShipping_NoSingleWarehouseCovers_SplitsFromMostToLeastAvailable()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 2), Stock("WH-B", 3), Stock("WH-C", 1)];

        var allocations = StockRules.AllocateShipping(6, stocks);

        Assert.Equal([new Allocation("WH-B", 3), new Allocation("WH-A", 2), new Allocation("WH-C", 1)], allocations);
    }

    [Fact]
    public void AllocateShipping_TieInAvailability_PicksWarehouseIdOrder()
    {
        WarehouseStock[] stocks = [Stock("WH-B", 5), Stock("WH-A", 5)];

        var allocations = StockRules.AllocateShipping(2, stocks);

        Assert.Equal([new Allocation("WH-A", 2)], allocations);
    }

    [Fact]
    public void AllocateShipping_QuantityEqualsTotalStock_AllocatesEverything()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 2), Stock("WH-B", 1)];

        var allocations = StockRules.AllocateShipping(3, stocks);

        Assert.NotNull(allocations);
        Assert.Equal(3, allocations.Sum(a => a.Quantity));
    }

    [Fact]
    public void AllocateShipping_QuantityExceedsTotalStock_ReturnsNull()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 2), Stock("WH-B", 1)];

        Assert.Null(StockRules.AllocateShipping(4, stocks));
    }

    [Fact]
    public void AllocateShipping_WarehouseWithoutShipping_IsIgnored()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 10, shipping: false), Stock("WH-B", 1)];

        Assert.Null(StockRules.AllocateShipping(2, stocks));
    }

    [Fact]
    public void AllocatePickup_ChosenWarehouseCovers_TakesEverythingFromIt()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 10), Stock("WH-B", 2)];

        var allocations = StockRules.AllocatePickup(2, "WH-B", stocks);

        Assert.Equal([new Allocation("WH-B", 2)], allocations);
    }

    [Theory]
    [InlineData("WH-B", 3)] // no alcanza, aunque otra sucursal sí tenga
    [InlineData("WH-X", 1)] // sucursal inexistente
    [InlineData(null, 1)]
    public void AllocatePickup_ChosenWarehouseCannotCover_ReturnsNull(string? warehouseId, int quantity)
    {
        WarehouseStock[] stocks = [Stock("WH-A", 10), Stock("WH-B", 2)];

        Assert.Null(StockRules.AllocatePickup(quantity, warehouseId, stocks));
    }

    [Fact]
    public void AllocatePickup_WarehouseWithoutPickup_ReturnsNull()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 10, pickup: false)];

        Assert.Null(StockRules.AllocatePickup(1, "WH-A", stocks));
    }

    [Fact]
    public void FindIssue_InactiveProduct_ReturnsProductInactiveEvenWithStock()
    {
        var issue = StockRules.FindIssue(productActive: false, 1, [Stock("WH-A", 10)]);

        Assert.Equal(LineIssues.ProductInactive, issue);
    }

    [Fact]
    public void FindIssue_NoStockAnywhere_ReturnsOutOfStock()
    {
        var issue = StockRules.FindIssue(productActive: true, 1, [Stock("WH-A", 0), Stock("WH-B", 0)]);

        Assert.Equal(LineIssues.OutOfStock, issue);
    }

    [Theory]
    [InlineData(5, null)]
    [InlineData(6, LineIssues.InsufficientStock)]
    public void FindIssue_CartAgainstTotalStock_FlagsOnlyAboveTheTotal(int quantity, string? expected)
    {
        WarehouseStock[] stocks = [Stock("WH-A", 3), Stock("WH-B", 2)];

        var issue = StockRules.FindIssue(productActive: true, quantity, stocks);

        Assert.Equal(expected, issue);
    }

    [Theory]
    [InlineData("WH-A", null)]
    [InlineData("WH-B", LineIssues.InsufficientStockAtWarehouse)]
    public void FindIssue_Pickup_ChecksOnlyTheChosenWarehouse(string warehouseId, string? expected)
    {
        WarehouseStock[] stocks = [Stock("WH-A", 3), Stock("WH-B", 2)];

        var issue = StockRules.FindIssue(productActive: true, 3, stocks, FulfillmentMethod.Pickup, warehouseId);

        Assert.Equal(expected, issue);
    }

    [Fact]
    public void FindIssue_ShippingSplitAcrossWarehouses_IsFine()
    {
        WarehouseStock[] stocks = [Stock("WH-A", 3), Stock("WH-B", 2)];

        Assert.Null(StockRules.FindIssue(productActive: true, 5, stocks, FulfillmentMethod.Shipping));
    }

    [Fact]
    public void PickupAlternatives_ListsOnlyWarehousesThatCoverTheWholeLine()
    {
        WarehouseStock[] stocks = [Stock("WH-C", 4), Stock("WH-A", 3), Stock("WH-B", 2), Stock("WH-D", 9, pickup: false)];

        var alternatives = StockRules.PickupAlternatives(3, stocks);

        Assert.Equal(["WH-A", "WH-C"], alternatives);
    }
}
