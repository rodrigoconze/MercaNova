using MercaNova.Api.Catalog;

namespace MercaNova.Tests.Unit.Catalog;

public class InventoryStatusTests
{
    [Theory]
    [InlineData(0, InventoryStatus.OutOfStock)]
    [InlineData(1, InventoryStatus.LowStock)]
    [InlineData(3, InventoryStatus.LowStock)]
    [InlineData(4, InventoryStatus.InStock)]
    [InlineData(50, InventoryStatus.InStock)]
    public void FromAvailable_Quantity_ReturnsDocumentedStatus(int available, string expected)
    {
        var status = InventoryStatus.FromAvailable(available);

        Assert.Equal(expected, status);
    }
}
