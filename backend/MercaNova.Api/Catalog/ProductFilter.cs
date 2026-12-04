using System.Globalization;

namespace MercaNova.Api.Catalog;

public enum ProductSort
{
    Relevance,
    PriceAsc,
    PriceDesc,
    Rating,
}

/// <summary>
/// Filtros del listado ya validados. Se aplican en SQL (<see cref="ProductQueries.ApplyFilter"/>) sobre
/// productos activos, con precio y stock del momento (reglas 1 y 5).
/// </summary>
public sealed record ProductFilter(
    string? Text = null,
    string? CategoryId = null,
    string? BrandId = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    bool InStockOnly = false,
    IReadOnlyList<ProductSpecFilter>? Specs = null,
    string? ExcludedBrandId = null);

public sealed record ProductSpecFilter(string Name, string? Value, decimal? Min, decimal? Max);

/// <summary>Query string de GET /api/products, tal como llega (todo opcional).</summary>
public sealed record ProductListQuery(
    string? Q,
    string? Category,
    string? Brand,
    decimal? MinPrice,
    decimal? MaxPrice,
    bool? InStock,
    string? Sort,
    int? Page,
    int? PageSize)
{
    public const int MaxQueryLength = 200;
    public const int DefaultPageSize = 24;
    public const int MaxPageSize = 48;

    private static readonly Dictionary<string, ProductSort> Sorts = new(StringComparer.Ordinal)
    {
        ["relevance"] = ProductSort.Relevance,
        ["price_asc"] = ProductSort.PriceAsc,
        ["price_desc"] = ProductSort.PriceDesc,
        ["rating"] = ProductSort.Rating,
    };

    /// <summary>Valida rangos y valores; las claves de error son los nombres de los parámetros.</summary>
    public (ProductFilter Filter, ProductSort Sort, int Page, int PageSize, Dictionary<string, string[]> Errors) Validate()
    {
        var errors = new Dictionary<string, string[]>();
        var text = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();

        if (text?.Length > MaxQueryLength)
        {
            errors["q"] = [$"La búsqueda admite hasta {MaxQueryLength} caracteres."];
        }

        if (MinPrice < 0)
        {
            errors["minPrice"] = ["El precio mínimo no puede ser negativo."];
        }

        if (MaxPrice < 0)
        {
            errors["maxPrice"] = ["El precio máximo no puede ser negativo."];
        }
        else if (MinPrice > MaxPrice)
        {
            errors["maxPrice"] = ["El precio máximo tiene que ser mayor o igual al mínimo."];
        }

        var sort = ProductSort.Relevance;
        if (Sort is not null && !Sorts.TryGetValue(Sort, out sort))
        {
            errors["sort"] = [$"Orden no válido. Valores posibles: {string.Join(", ", Sorts.Keys)}."];
        }

        if (Page < 1)
        {
            errors["page"] = ["La página empieza en 1."];
        }

        if (PageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [string.Create(CultureInfo.InvariantCulture, $"El tamaño de página va de 1 a {MaxPageSize}.")];
        }

        var filter = new ProductFilter(
            text,
            string.IsNullOrWhiteSpace(Category) ? null : Category.Trim(),
            string.IsNullOrWhiteSpace(Brand) ? null : Brand.Trim(),
            MinPrice,
            MaxPrice,
            InStock ?? false);
        return (filter, sort, Page ?? 1, PageSize ?? DefaultPageSize, errors);
    }
}
