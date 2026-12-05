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
    string? Subcategory,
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
    /// Requiere lo que carga <see cref="ProductQueries.WithSummaryData"/>. Precio y stock salen de la base
    /// en el momento de la consulta.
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
            SubcategoryFor(p),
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

    /// <summary>
    /// En auriculares la subcategoría del dataset contradice a las specs (D4, D5, regla 7): el tipo se toma
    /// de la spec `Form Factor`, y si no tiene valor queda sin dato (null) en lugar de mostrar uno incorrecto.
    /// </summary>
    private static string? SubcategoryFor(Product p) =>
        p.Category.Name == CatalogNames.HeadphonesCategory
            ? p.Specs.FirstOrDefault(s => s.AttributeName == CatalogNames.FormFactorSpec)?.ValueText
            : p.Subcategory;
}

public static class CatalogNames
{
    public const string HeadphonesCategory = "Headphones";
    public const string FormFactorSpec = "Form Factor";
}

/// <summary>Schema Category.</summary>
public sealed record CategoryDto(string CategoryId, string Name, IReadOnlyList<SubcategoryDto> Subcategories);
internal sealed record CatalogAttribute(string Name, string[] TextValues, bool Numeric, string? Unit);

public sealed record SubcategoryDto(string SubcategoryId, string Name);

/// <summary>Schema ProductPage.</summary>
public sealed record ProductPageDto(IReadOnlyList<ProductSummaryDto> Items, int Page, int PageSize, int Total);

/// <summary>Schema Spec: <see cref="HasValue"/> = false es "sin dato", nunca "No" (regla 4).</summary>
public sealed record SpecDto(string Group, string Name, bool HasValue, string? ValueText, decimal? ValueNumber, string? Unit)
{
    public static SpecDto From(ProductSpec s) =>
        new(s.AttributeGroup, s.AttributeName, s.HasValue, s.ValueText, s.ValueNumber, s.Unit);
}

public sealed record DimensionsDto(decimal? Width, decimal? Height, decimal? Depth);

/// <summary>Schema ProductDetail: ProductSummary + detalle, con las mismas propiedades en el mismo nivel.</summary>
public sealed record ProductDetailDto(
    string ProductId,
    string Sku,
    string Name,
    string Brand,
    string Category,
    string? Subcategory,
    string? ShortDescription,
    IReadOnlyList<string> KeyFeatures,
    string? ImageUrl,
    decimal? Rating,
    int? ReviewCount,
    decimal CurrentPrice,
    decimal ListPrice,
    int DiscountPercent,
    AvailabilityDto Availability,
    string? Description,
    IReadOnlyList<string> RecommendedFor,
    IReadOnlyList<string> NotRecommendedFor,
    string? Color,
    decimal? WeightKg,
    DimensionsDto? DimensionsCm,
    int? WarrantyMonths,
    int? ReturnDays,
    DateOnly? LaunchDate,
    IReadOnlyList<SpecDto> Specs,
    IReadOnlyList<ProductSummaryDto> Alternatives,
    IReadOnlyList<ProductSummaryDto> Accessories,
    DateTime PriceUpdatedAt)
{
    public static ProductDetailDto From(
        Product p,
        IReadOnlyList<ProductSpec> specs,
        IReadOnlyList<ProductSummaryDto> alternatives,
        IReadOnlyList<ProductSummaryDto> accessories)
    {
        var s = ProductSummaryDto.From(p);
        return new ProductDetailDto(
            s.ProductId, s.Sku, s.Name, s.Brand, s.Category, s.Subcategory, s.ShortDescription, s.KeyFeatures, s.ImageUrl,
            s.Rating, s.ReviewCount, s.CurrentPrice, s.ListPrice, s.DiscountPercent, s.Availability,
            p.Description,
            p.RecommendedFor,
            p.NotRecommendedFor,
            p.Color,
            p.WeightKg,
            p.WidthCm is null && p.HeightCm is null && p.DepthCm is null ? null : new DimensionsDto(p.WidthCm, p.HeightCm, p.DepthCm),
            p.WarrantyMonths,
            p.ReturnDays,
            p.LaunchDate,
            specs
                .OrderBy(x => x.AttributeGroup, StringComparer.Ordinal)
                .ThenBy(x => x.AttributeName, StringComparer.Ordinal)
                .Select(SpecDto.From)
                .ToList(),
            alternatives,
            accessories,
            p.Price!.UpdatedAt);
    }
}
