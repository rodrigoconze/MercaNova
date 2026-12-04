namespace MercaNova.Api.Catalog;

/// <summary>Schema Warehouse del contrato.</summary>
public sealed record WarehouseDto(string WarehouseId, string Name, string City, string? Department, bool PickupEnabled)
{
    public static WarehouseDto From(Warehouse w) => new(w.WarehouseId, w.Name, w.City, w.Department, w.PickupEnabled);
}

/// <summary>Schema Availability: stock total entre depósitos, leído de la base en el momento (regla 1).</summary>
public sealed record AvailabilityDto(int AvailableQty, string Status)
{
    public const string InStock = "in_stock";
    public const string LowStock = "low_stock";
    public const string OutOfStock = "out_of_stock";

    /// <summary>Misma regla que <see cref="InventoryStatus.FromAvailable"/>, aplicada al total entre depósitos.</summary>
    public static AvailabilityDto FromTotal(int availableQty) => new(
        availableQty,
        InventoryStatus.FromAvailable(availableQty) switch
        {
            InventoryStatus.OutOfStock => OutOfStock,
            InventoryStatus.LowStock => LowStock,
            _ => InStock,
        });
}

/// <summary>Schema ProductSummary del contrato.</summary>
public sealed record ProductSummaryDto(
    string ProductId,
    string Sku,
    string Name,
    string Brand,
    string Category,
    string Subcategory,
    string? ShortDescription,
    IReadOnlyList<string> KeyFeatures,
    string? ImageUrl,
    decimal? Rating,
    int? ReviewCount,
    decimal CurrentPrice,
    decimal ListPrice,
    int DiscountPercent,
    AvailabilityDto Availability)
{
    /// <summary>
    /// Requiere Brand, Category, Price e Inventory cargados (ver <see cref="ProductQueries.WithSummaryData"/>).
    /// Precio y stock salen de la base en el momento de la consulta.
    /// </summary>
    public static ProductSummaryDto From(Product p)
    {
        var price = p.Price ?? throw new InvalidOperationException($"El producto {p.ProductId} no tiene precio cargado.");
        return new ProductSummaryDto(
            p.ProductId,
            p.Sku,
            p.Name,
            p.Brand.Name,
            p.Category.Name,
            p.Subcategory,
            p.ShortDescription,
            p.KeyFeatures,
            p.ImageUrl,
            p.Rating,
            p.ReviewCount,
            price.CurrentPrice,
            price.ListPrice,
            price.DiscountPercent,
            AvailabilityDto.FromTotal(p.Inventory.Sum(i => i.AvailableQty)));
    }
}
