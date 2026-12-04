using MercaNova.Api.Common;

namespace MercaNova.Tests.Unit.Common;

public class SessionTests
{
    [Fact]
    public void TryParse_ValidUuid_ReturnsTrueAndId()
    {
        var id = Guid.NewGuid();

        var ok = Session.TryParse(id.ToString(), out var parsed);

        Assert.True(ok);
        Assert.Equal(id, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-uuid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void TryParse_MissingInvalidOrEmptyUuid_ReturnsFalse(string? value)
    {
        var ok = Session.TryParse(value, out _);

        Assert.False(ok);
    }
}
