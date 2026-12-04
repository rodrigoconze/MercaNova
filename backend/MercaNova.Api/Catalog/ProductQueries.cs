using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Catalog;

public static class ProductQueries
{
    /// <summary>Configuración de full-text: la misma de la columna generada search_vector (textos del dataset en inglés).</summary>
    public const string TextSearchConfig = "english";

    /// <summary>
    /// Carga lo necesario para <see cref="ProductSummaryDto.From"/>: marca, categoría, precio, stock por
    /// depósito y, de las specs, solo `Form Factor` (tipo de auricular).
    /// </summary>
    public static IQueryable<Product> WithSummaryData(this IQueryable<Product> products) =>
        products
            .Include(p => p.Specs.Where(s => s.AttributeName == CatalogNames.FormFactorSpec))
            .Include(p => p.Brand)
            .Include(p => p.Category)
            .Include(p => p.Price)
            .Include(p => p.Inventory)
            .ThenInclude(i => i.Warehouse)
            .AsSplitQuery();

    /// <summary>
    /// Filtros en SQL sobre el precio y el stock actuales. El filtro de activos lo agrega el filtro global
    /// de EF Core. El texto busca con full-text (websearch_to_tsquery) o como fragmento del nombre o la marca,
    /// para que funcionen modelos y nombres parciales ("WH-1000", "logi").
    /// </summary>
    public static IQueryable<Product> ApplyFilter(this IQueryable<Product> products, ProductFilter filter)
    {
        if (filter.Text is { } text)
        {
            var pattern = "%" + EscapeLike(text) + "%";
            products = products.Where(p =>
                p.SearchVector.Matches(EF.Functions.WebSearchToTsQuery(TextSearchConfig, text))
                || EF.Functions.ILike(p.Name, pattern, @"\")
                || EF.Functions.ILike(p.Brand.Name, pattern, @"\"));
        }

        if (filter.CategoryId is { } categoryId)
        {
            products = products.Where(p => p.CategoryId == categoryId);
        }

        if (filter.BrandId is { } brandId)
        {
            products = products.Where(p => p.BrandId == brandId);
        }

        if (filter.ExcludedBrandId is { } excludedBrandId)
        {
            products = products.Where(p => p.BrandId != excludedBrandId);
        }

        if (filter.MinPrice is { } min)
        {
            products = products.Where(p => p.Price!.CurrentPrice >= min);
        }

        if (filter.MaxPrice is { } max)
        {
            products = products.Where(p => p.Price!.CurrentPrice <= max);
        }

        if (filter.InStockOnly)
        {
            products = products.Where(p => p.Inventory.Sum(i => i.AvailableQty) > 0);
        }

        foreach (var spec in filter.Specs ?? [])
        {
            var pattern = spec.Value is null ? null : EscapeLike(spec.Value);
            products = products.Where(product => product.Specs.Any(value =>
                value.AttributeName == spec.Name &&
                (pattern == null || (value.ValueText != null && EF.Functions.ILike(value.ValueText, pattern, @"\"))) &&
                (spec.Min == null || value.ValueNumber >= spec.Min) &&
                (spec.Max == null || value.ValueNumber <= spec.Max)));
        }

        return products;
    }

    /// <summary>
    /// Orden del listado, siempre con product_id al final para que la paginación sea estable.
    /// Relevancia: con texto, el ranking de full-text; sin texto, primero los que tienen stock y después
    /// los mejor calificados.
    /// </summary>
    public static IQueryable<Product> ApplySort(this IQueryable<Product> products, ProductSort sort, string? text)
    {
        IOrderedQueryable<Product> ordered = sort switch
        {
            ProductSort.PriceAsc => products.OrderBy(p => p.Price!.CurrentPrice),
            ProductSort.PriceDesc => products.OrderByDescending(p => p.Price!.CurrentPrice),
            ProductSort.Rating => products.OrderBy(p => p.Rating == null).ThenByDescending(p => p.Rating).ThenByDescending(p => p.ReviewCount),
            _ when text is not null => products.OrderByDescending(p =>
                p.SearchVector.Rank(EF.Functions.WebSearchToTsQuery(TextSearchConfig, text))),
            _ => products
                .OrderByDescending(p => p.Inventory.Sum(i => i.AvailableQty) > 0)
                .ThenBy(p => p.Rating == null)
                .ThenByDescending(p => p.Rating),
        };
        return ordered.ThenBy(p => p.ProductId);
    }

    private static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
