using MercaNova.Api.Checkout;

namespace MercaNova.Tests.Unit.Checkout;

public class OrderNumbersTests
{
    [Theory]
    [InlineData(1, "MN-000001")]
    [InlineData(123, "MN-000123")]
    [InlineData(999_999, "MN-999999")]
    [InlineData(1_000_000, "MN-1000000")]
    [InlineData(1_000_001, "MN-1000001")]
    public void Format_SequenceNumber_PadsToSixDigitsWithoutTruncating(long number, string expected)
    {
        var orderNumber = OrderNumbers.Format(number);

        Assert.Equal(expected, orderNumber);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Format_NonPositiveNumber_Throws(long number)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderNumbers.Format(number));
    }
}
