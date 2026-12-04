using NpgsqlTypes;

namespace MercaNova.Api.Catalog;

// Entidades del catálogo, importadas del dataset (D18). Identificadores del dataset como claves
// (product_id, brand_id, ...): los productos se identifican por product_id porque hay nombres repetidos.

public sealed class Brand
{
    public required string BrandId { get; set; }
    public required string Name { get; set; }
    public string? CountryOfOrigin { get; set; }
    public string? Positioning { get; set; }
}

public sealed class Category
{
    public required string CategoryId { get; set; }
    public required string Name { get; set; }
    public string? Department { get; set; }
    public List<Subcategory> Subcategories { get; set; } = [];
}

public sealed class Subcategory
{
    public required string SubcategoryId { get; set; }
    public required string CategoryId { get; set; }
    public required string Name { get; set; }
    public int SortOrder { get; set; }
}

public sealed class Product
{
    public required string ProductId { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public required string BrandId { get; set; }
    public Brand Brand { get; set; } = null!;
    public required string CategoryId { get; set; }
    public Category Category { get; set; } = null!;

    /// <summary>
    /// Nombre de la subcategoría tal como viene en el dataset. En auriculares contradice las specs
    /// (D4, D5): para tipo y conectividad se usan `Form Factor` y `Wireless`, no este campo.
    /// </summary>
    public required string Subcategory { get; set; }

    public string? ShortDescription { get; set; }
    public string? Description { get; set; }
    public List<string> RecommendedFor { get; set; } = [];
    public List<string> NotRecommendedFor { get; set; } = [];
    public List<string> KeyFeatures { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public string? Color { get; set; }
    public decimal? WeightKg { get; set; }
    public decimal? WidthCm { get; set; }
    public decimal? HeightCm { get; set; }
    public decimal? DepthCm { get; set; }
    public int? WarrantyMonths { get; set; }
    public int? ReturnDays { get; set; }
    public decimal? Rating { get; set; }
    public int? ReviewCount { get; set; }
    public DateOnly? LaunchDate { get; set; }

    /// <summary>
    /// Inactivos: se importan pero no se muestran, buscan, recomiendan ni venden (regla 5).
    /// El filtro global <see cref="Persistence.QueryFilters.ActiveProducts"/> lo aplica en SQL.
    /// </summary>
    public bool Active { get; set; }

    public string? ImageUrl { get; set; }

    /// <summary>Columna generada por Postgres para la búsqueda full-text (sin LLM).</summary>
    public NpgsqlTsVector SearchVector { get; set; } = null!;

    public List<ProductSpec> Specs { get; set; } = [];
    public Price? Price { get; set; }
    public List<Inventory> Inventory { get; set; } = [];
    public List<ProductRelation> Relations { get; set; } = [];
}

/// <summary>Spec de un producto. Si <see cref="ValueText"/> y <see cref="ValueNumber"/> son null, es "sin dato" (nunca "No").</summary>
public sealed class ProductSpec
{
    public required string ProductId { get; set; }
    public required string AttributeName { get; set; }
    public required string AttributeGroup { get; set; }
    public string? ValueText { get; set; }
    public decimal? ValueNumber { get; set; }
    public string? Unit { get; set; }

    public bool HasValue => ValueText is not null || ValueNumber is not null;
}

public sealed class Price
{
    public required string ProductId { get; set; }
    public required string Currency { get; set; }
    public decimal ListPrice { get; set; }
    public decimal CurrentPrice { get; set; }
    public int DiscountPercent { get; set; }
    public bool TaxIncluded { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class Warehouse
{
    public required string WarehouseId { get; set; }
    public required string Name { get; set; }
    public required string City { get; set; }
    public string? Department { get; set; }
    public string? Country { get; set; }
    public bool PickupEnabled { get; set; }
    public bool ShippingEnabled { get; set; }
}

/// <summary>
/// Stock por producto y depósito. El stock vendible es <see cref="AvailableQty"/>. Una compra descuenta
/// <see cref="OnHandQty"/> y <see cref="AvailableQty"/> y no toca <see cref="ReservedQty"/> (reservas de otros canales).
/// La base exige available = on_hand − reserved y cantidades ≥ 0 (CHECK).
/// </summary>
public sealed class Inventory
{
    public required string ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public required string WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public int OnHandQty { get; set; }
    public int ReservedQty { get; set; }
    public int AvailableQty { get; set; }

    /// <summary>Valor del dataset ("In stock", "Low stock", "Out of stock"); tras una compra se recalcula con <see cref="InventoryStatus.FromAvailable"/>.</summary>
    public required string Status { get; set; }

    public DateTime UpdatedAt { get; set; }
}

public sealed class ProductRelation
{
    public required string ProductId { get; set; }
    public required string RelatedProductId { get; set; }
    public Product RelatedProduct { get; set; } = null!;
    public required string RelationType { get; set; }
    public decimal Strength { get; set; }
}

public static class RelationTypes
{
    public const string AlternativeTo = "alternative_to";
    public const string AccessoryFor = "accessory_for";
    public const string OftenBoughtWith = "often_bought_with";

    public static readonly IReadOnlySet<string> All = new HashSet<string>([AlternativeTo, AccessoryFor, OftenBoughtWith]);
}

/// <summary>
/// Estados de inventario del dataset. En el dataset el estado no es función exacta del stock
/// (hay filas "In stock" con 1 a 3 unidades), así que al importar se respeta el valor y
/// después de una compra se recalcula con una regla propia: 0 = Out, 1 a 3 = Low, más = In.
/// </summary>
public static class InventoryStatus
{
    public const string InStock = "In stock";
    public const string LowStock = "Low stock";
    public const string OutOfStock = "Out of stock";
    public const int LowStockThreshold = 3;

    public static readonly IReadOnlySet<string> All = new HashSet<string>([InStock, LowStock, OutOfStock]);

    public static string FromAvailable(int availableQty) => availableQty switch
    {
        <= 0 => OutOfStock,
        <= LowStockThreshold => LowStock,
        _ => InStock,
    };
}
