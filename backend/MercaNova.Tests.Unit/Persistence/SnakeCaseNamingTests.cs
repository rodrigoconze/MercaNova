using MercaNova.Api.Persistence;

namespace MercaNova.Tests.Unit.Persistence;

public class SnakeCaseNamingTests
{
    [Theory]
    [InlineData("ProductId", "product_id")]
    [InlineData("OnHandQty", "on_hand_qty")]
    [InlineData("WeightKg", "weight_kg")]
    [InlineData("HTTPStatus", "http_status")]
    [InlineData("PK_products", "pk_products")]
    [InlineData("name", "name")]
    public void ToSnakeCase_PascalCase_ReturnsSnakeCase(string name, string expected)
    {
        var snake = SnakeCaseNaming.ToSnakeCase(name);

        Assert.Equal(expected, snake);
    }
}
