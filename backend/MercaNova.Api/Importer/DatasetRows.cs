namespace MercaNova.Api.Importer;

// Modelo intermedio del Excel: una fila por registro, ya convertida a tipos .NET, con el número de
// fila para que los errores de validación digan dónde está el problema.

public sealed record Dataset(
    IReadOnlyList<BrandRow> Brands,
    IReadOnlyList<CategoryRow> Categories,
    IReadOnlyList<WarehouseRow> Warehouses,
    IReadOnlyList<ProductRow> Products,
    IReadOnlyList<SpecRow> Specs,
    IReadOnlyList<PriceRow> Prices,
    IReadOnlyList<InventoryRow> Inventory,
    IReadOnlyList<RelationRow> Relations);

public sealed record BrandRow(int Row, string BrandId, string Name, string? CountryOfOrigin, string? Positioning);

/// <summary>Hoja Categories: una fila por subcategoría, con los datos de su categoría repetidos.</summary>
public sealed record CategoryRow(
    int Row, string CategoryId, string CategoryName, string SubcategoryId, string SubcategoryName, string? Department, int SortOrder);

public sealed record WarehouseRow(
    int Row, string WarehouseId, string Name, string City, string? Department, string? Country, bool PickupEnabled, bool ShippingEnabled);

public sealed record ProductRow(
    int Row,
    string ProductId,
    string Sku,
    string Name,
    string BrandName,
    string BrandId,
    string CategoryName,
    string SubcategoryName,
    string? ShortDescription,
    string? Description,
    IReadOnlyList<string> RecommendedFor,
    IReadOnlyList<string> NotRecommendedFor,
    IReadOnlyList<string> KeyFeatures,
    IReadOnlyList<string> Tags,
    string? Color,
    decimal? WeightKg,
    decimal? WidthCm,
    decimal? HeightCm,
    decimal? DepthCm,
    int? WarrantyMonths,
    int? ReturnDays,
    decimal? Rating,
    int? ReviewCount,
    DateOnly? LaunchDate,
    bool Active,
    string? ImageUrl);

public sealed record SpecRow(
    int Row, string ProductId, string AttributeGroup, string AttributeName, string? ValueText, decimal? ValueNumber, string? Unit);

public sealed record PriceRow(
    int Row, string ProductId, string Currency, decimal ListPrice, decimal CurrentPrice, int DiscountPercent, bool TaxIncluded, DateTime UpdatedAt);

public sealed record InventoryRow(
    int Row, string ProductId, string WarehouseId, int OnHandQty, int ReservedQty, int AvailableQty, string Status, DateTime UpdatedAt);

public sealed record RelationRow(int Row, string ProductId, string RelatedProductId, string RelationType, decimal Strength);
