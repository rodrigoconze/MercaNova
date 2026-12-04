using MercaNova.Api.Checkout;

namespace MercaNova.Tests.Unit.Checkout;

public class CartHashTests
{
    [Fact]
    public void Compute_SameLinesInDifferentOrder_ReturnsSameHash()
    {
        var a = CartHash.Compute([("MN-A", 1), ("MN-B", 2)]);
        var b = CartHash.Compute([("MN-B", 2), ("MN-A", 1)]);

        Assert.Equal(a, b);
    }

    [Fact]
    public void Compute_DifferentQuantity_ReturnsDifferentHash()
    {
        var a = CartHash.Compute([("MN-A", 1)]);
        var b = CartHash.Compute([("MN-A", 2)]);

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Compute_ExtraLine_ReturnsDifferentHash()
    {
        var a = CartHash.Compute([("MN-A", 1)]);
        var b = CartHash.Compute([("MN-A", 1), ("MN-B", 1)]);

        Assert.NotEqual(a, b);
    }
}
