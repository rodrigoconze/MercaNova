using System.Diagnostics;
using MercaNova.Api.Common;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Catalog;

/// <summary>Resultado del listado con el modo de búsqueda usado (header X-Search-Mode).</summary>
public sealed record ProductSearchResult(ProductPageDto Page, string SearchMode);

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
public sealed class CatalogService(MercaNovaDbContext db, ILogger<CatalogService> logger)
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

        var started = Stopwatch.GetTimestamp();
        var products = db.Products.AsNoTracking().ApplyFilter(filter);
        var total = await products.CountAsync(cancellationToken);
        var pageIds = await products
            .ApplySort(sort, filter.Text)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => p.ProductId)
            .ToListAsync(cancellationToken);
        var items = await LoadSummariesAsync(pageIds, cancellationToken);
        var mode = filter.Text is null ? SearchModes.None : SearchModes.FullText;

        logger.LogDebug(
            "Product search {SearchMode}: {ResultCount} of {Total} results in {ElapsedMs} ms",
            mode, items.Count, total, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return new ProductSearchResult(new ProductPageDto(items, page, pageSize, total), mode);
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
    private async Task<IReadOnlyList<ProductSummaryDto>> LoadSummariesAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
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
