using MercaNova.Api.Catalog;

namespace MercaNova.Api.Cart;

/// <summary>Schema CartLine. <see cref="Issue"/> es null si la línea se puede comprar.</summary>
public sealed record CartLineDto(
    ProductSummaryDto Product,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    string? Issue,
    IReadOnlyList<WarehouseDto> PickupAlternatives);

/// <summary>Schema Cart: precios y stock actuales (regla 1).</summary>
public sealed record CartDto(IReadOnlyList<CartLineDto> Lines, int ItemCount, decimal Subtotal, string Currency)
{
    public const string Usd = "USD";

    [System.Text.Json.Serialization.JsonIgnore]
    internal CartChange? Change { get; init; }

    public static CartDto Empty { get; } = new([], 0, 0m, Usd);

    public static CartDto From(IReadOnlyList<CartLineDto> lines) =>
        new(lines, lines.Sum(l => l.Quantity), lines.Sum(l => l.LineTotal), Usd);
}

public sealed record AddCartItemRequest(string? ProductId, int? Quantity);

public sealed record UpdateCartItemRequest(int? Quantity);

internal sealed record CartChange(Guid CartId, string ProductId, int BeforeQuantity, int AfterQuantity, DateTime Revision);
