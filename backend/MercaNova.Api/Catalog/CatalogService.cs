using System.Diagnostics;
using MercaNova.Api.Common;
using MercaNova.Api.Persistence;
using MercaNova.Api.Search;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Catalog;

/// <summary>Resultado del listado con el modo de búsqueda usado (header X-Search-Mode).</summary>
public sealed record ProductSearchResult(ProductPageDto Page, string SearchMode);
internal sealed record ComparisonProduct(ProductSummaryDto Summary, IReadOnlyList<SpecDto> Specs);

public static class SearchModes
{
    public const string Semantic = "semantic";
    public const string FullText = "fulltext";
    public const string None = "none";
}

/// <summary>
/// Catálogo (RF-01 a RF-03): solo productos activos (regla 5), con precio y stock leídos de la base en
/// cada consulta (regla 1).
/// </summary>
public sealed class CatalogService(MercaNovaDbContext db, SemanticProductSearch semanticSearch, ILogger<CatalogService> logger)
{
    /// <summary>Cantidad máxima de alternativas y accesorios en el detalle.</summary>
    public const int MaxRelated = 4;

    public async Task<IReadOnlyList<WarehouseDto>> GetWarehousesAsync(CancellationToken cancellationToken) =>
        await db.Warehouses
            .AsNoTracking()
            .OrderBy(w => w.WarehouseId)
            .Select(w => new WarehouseDto(w.WarehouseId, w.Name, w.City, w.Department, w.PickupEnabled))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken)
    {
        var categories = await db.Categories
            .AsNoTracking()
            .Include(c => c.Subcategories)
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);

        return categories
            .Select(c => new CategoryDto(
                c.CategoryId,
                c.Name,
                c.Subcategories
                    .OrderBy(s => s.SortOrder)
                    .Select(s => new SubcategoryDto(s.SubcategoryId, s.Name))
                    .ToList()))
            .ToList();
    }

    public async Task<ServiceResult<ProductSearchResult>> SearchProductsAsync(ProductListQuery query, CancellationToken cancellationToken)
    {
        var (filter, sort, page, pageSize, errors) = query.Validate();
        if (errors.Count > 0)
        {
            return ServiceError.Validation(errors, StatusCodes.Status400BadRequest);
        }

        return await SearchAsync(filter, sort, page, pageSize, cancellationToken);
    }

    internal async Task<ProductSearchResult> SearchAsync(
        ProductFilter filter, ProductSort sort, int page, int pageSize, CancellationToken cancellationToken,
        string? provider = null, bool useSemantic = true)
    {
        var started = Stopwatch.GetTimestamp();
        var candidates = db.Products.AsNoTracking().ApplyFilter(filter with { Text = null });
        var ranked = useSemantic && filter.Text is { } text
            ? await semanticSearch.TryRankAsync(candidates, text, cancellationToken, provider)
            : null;
        var products = ranked is null
            ? db.Products.AsNoTracking().ApplyFilter(filter)
            : ranked.Select(match => match.Product);
        var total = await products.CountAsync(cancellationToken);
        var sortedIds = ranked is not null && sort == ProductSort.Relevance
            ? ranked.OrderBy(match => match.Distance).ThenBy(match => match.Product.ProductId).Select(match => match.Product.ProductId)
            : products.ApplySort(sort, filter.Text).Select(product => product.ProductId);
        var offset = (long)(page - 1) * pageSize;
        var pageIds = offset < total
            ? await sortedIds.Skip((int)offset).Take(pageSize).ToListAsync(cancellationToken)
            : [];
        var items = await LoadSummariesAsync(pageIds, cancellationToken);
        var mode = ranked is not null ? SearchModes.Semantic : filter.Text is null ? SearchModes.None : SearchModes.FullText;

        logger.LogDebug(
            "Product search {SearchMode}: {ResultCount} of {Total} results in {ElapsedMs} ms",
            mode, items.Count, total, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return new ProductSearchResult(new ProductPageDto(items, page, pageSize, total), mode);
    }

    internal async Task<string?> ResolveCategoryAsync(string category, CancellationToken cancellationToken)
    {
        var normal = category.ToLowerInvariant();
        return await db.Categories.Where(c => c.CategoryId.ToLower() == normal || c.Name.ToLower() == normal)
            .Select(c => c.CategoryId).FirstOrDefaultAsync(cancellationToken);
    }

    internal async Task<string?> ResolveBrandAsync(string brand, CancellationToken cancellationToken)
    {
        var normal = brand.ToLowerInvariant();
        return await db.Brands.Where(b => b.BrandId.ToLower() == normal || b.Name.ToLower() == normal)
            .Select(b => b.BrandId).FirstOrDefaultAsync(cancellationToken);
    }

    internal async Task<List<string>> GetSpecNamesAsync(string? categoryId, CancellationToken cancellationToken) =>
        await db.Products.Where(p => p.Active && (categoryId == null || p.CategoryId == categoryId))
            .SelectMany(p => p.Specs.Select(s => s.AttributeName)).Distinct().OrderBy(name => name)
            .ToListAsync(cancellationToken);

    internal async Task<IReadOnlyList<CatalogAttribute>> GetAttributeOptionsAsync(string categoryId, CancellationToken cancellationToken)
    {
        var values = await db.Products.AsNoTracking().Where(product => product.Active && product.CategoryId == categoryId)
            .SelectMany(product => product.Specs)
            .Where(spec => spec.ValueText != null || spec.ValueNumber != null)
            .Select(spec => new { spec.AttributeName, spec.ValueText, spec.ValueNumber, spec.Unit })
            .Distinct().ToListAsync(cancellationToken);
        return values.GroupBy(value => value.AttributeName).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new CatalogAttribute(group.Key,
                group.Select(value => value.ValueText).OfType<string>().Where(text => !string.IsNullOrWhiteSpace(text))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Take(8).ToArray(),
                group.Any(value => value.ValueNumber is not null),
                group.Select(value => value.Unit).FirstOrDefault(unit => !string.IsNullOrWhiteSpace(unit)))).ToArray();
    }

    internal async Task<IReadOnlyList<ComparisonProduct>> GetComparisonProductsAsync(
        IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var summaries = await LoadSummariesAsync(ids, cancellationToken);
        var activeIds = summaries.Select(product => product.ProductId).ToArray();
        var specs = await db.ProductSpecs.AsNoTracking().Where(spec => activeIds.Contains(spec.ProductId))
            .ToListAsync(cancellationToken);
        var byProduct = specs.ToLookup(spec => spec.ProductId);
        return summaries.Select(summary => new ComparisonProduct(summary,
            byProduct[summary.ProductId].Select(SpecDto.From).ToArray())).ToArray();
    }

    /// <summary>Detalle de un producto activo; un inactivo o inexistente responde 404 (regla 5).</summary>
    public async Task<ServiceResult<ProductDetailDto>> GetProductAsync(string productId, CancellationToken cancellationToken)
    {
        var product = await db.Products
            .AsNoTracking()
            .WithSummaryData()
            .SingleOrDefaultAsync(p => p.ProductId == productId, cancellationToken);
        if (product is null)
        {
            return ServiceError.NotFound(ErrorCodes.ProductNotFound, "Producto no encontrado", "El producto no existe o ya no está a la venta.");
        }

        var specs = await db.ProductSpecs
            .AsNoTracking()
            .Where(s => s.ProductId == productId)
            .ToListAsync(cancellationToken);
        var alternatives = await LoadRelatedAsync(productId, RelationTypes.AlternativeTo, inStockOnly: true, cancellationToken);
        var accessories = await LoadRelatedAsync(productId, RelationTypes.AccessoryFor, inStockOnly: false, cancellationToken);

        return ProductDetailDto.From(product, specs, alternatives, accessories);
    }

    /// <summary>
    /// Productos relacionados activos, de mayor a menor fuerza de la relación. En el dataset
    /// (producto, relacionado, accessory_for) significa que el relacionado es accesorio del producto.
    /// </summary>
    private async Task<IReadOnlyList<ProductSummaryDto>> LoadRelatedAsync(
        string productId, string relationType, bool inStockOnly, CancellationToken cancellationToken)
    {
        var related = db.Products
            .AsNoTracking()
            .ApplyFilter(new ProductFilter(InStockOnly: inStockOnly));
        var ids = await db.ProductRelations
            .AsNoTracking()
            .Where(r => r.ProductId == productId && r.RelationType == relationType)
            .Join(related, r => r.RelatedProductId, p => p.ProductId, (r, p) => new { p.ProductId, r.Strength })
            .OrderByDescending(x => x.Strength)
            .ThenBy(x => x.ProductId)
            .Take(MaxRelated)
            .Select(x => x.ProductId)
            .ToListAsync(cancellationToken);
        return await LoadSummariesAsync(ids, cancellationToken);
    }

    /// <summary>Resúmenes de los productos activos indicados, en el mismo orden que <paramref name="ids"/>.</summary>
    internal async Task<IReadOnlyList<ProductSummaryDto>> LoadSummariesAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var products = await db.Products
            .AsNoTracking()
            .WithSummaryData()
            .Where(p => ids.Contains(p.ProductId))
            .ToDictionaryAsync(p => p.ProductId, cancellationToken);
        return ids.Where(products.ContainsKey).Select(id => ProductSummaryDto.From(products[id])).ToList();
    }
}
