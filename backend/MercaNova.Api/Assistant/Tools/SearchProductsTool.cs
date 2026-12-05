using MercaNova.Api.Catalog;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed class SearchProductsTool(CatalogService catalog) : IAssistantTool
{
    internal const string Name = "search_products";
    internal const string UnknownBrand = "unknown_brand";

    private sealed record SearchArgs(string? Query, string? Category, string? Brand, decimal? MinPrice, decimal? MaxPrice,
        bool? InStockOnly, int? Limit, List<SpecArgs?>? SpecFilters, string? Sort, string? ExcludeBrand);
    private sealed record SpecArgs(string? Name, string? Value, decimal? Min, decimal? Max);

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Find active products. Use English for an optional semantic query. Send hard constraints separately. Use price_asc for cheapest. For confirmed laptop charging over USB-C use category Laptops and the exact spec USB-C Charging=Yes. This spec does not document other port capabilities. Headphones use Form Factor and Wireless.",
        """
        {"type":"object","properties":{
          "query":{"type":"string","minLength":1,"maxLength":200},
          "category":{"type":"string","maxLength":80},"brand":{"type":"string","maxLength":80},
          "excludeBrand":{"type":"string","maxLength":80,"description":"Exact catalog brand to exclude"},
          "minPrice":{"type":"number","minimum":0},"maxPrice":{"type":"number","minimum":0},
          "inStockOnly":{"type":"boolean"},
          "limit":{"type":"integer","minimum":1,"maximum":5},
          "sort":{"type":"string","enum":["relevance","price_asc","price_desc"]},
          "specFilters":{"type":"array","maxItems":5,"items":{"type":"object","required":["name"],"properties":{
            "name":{"type":"string","minLength":1,"maxLength":80},
            "value":{"type":"string","minLength":1,"maxLength":80},
            "min":{"type":"number"},"max":{"type":"number"}
          }}}
        }}
        """);

    internal async Task<ToolResult> FindNameMatchesAsync(string name, CancellationToken cancellationToken,
        IReadOnlyList<string>? preferredIds = null)
    {
        var preferred = preferredIds is { Count: > 0 } ? await catalog.LoadSummariesAsync(preferredIds, cancellationToken) : [];
        var products = Match(preferred, name);
        if (products.Length == 0)
        {
            var result = await catalog.SearchAsync(new ProductFilter(Text: name), ProductSort.Relevance, 1, 5,
                cancellationToken, useSemantic: false);
            products = Match(result.Page.Items, name);
        }

        return new ToolResult(new { products = products.Select(ToolArguments.ProductFacts) }, products,
            $"{products.Length} verified name matches");
    }

    private static ProductSummaryDto[] Match(IEnumerable<ProductSummaryDto> products, string name)
    {
        var matches = products.Where(product => product.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            product.Sku.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var exact = matches.Where(product => product.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            product.Sku.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return exact.Length > 0 ? exact : matches;
    }

    internal async Task<CatalogAttributeContext?> DescribeCategoryAsync(string category, CancellationToken cancellationToken)
    {
        var categories = await catalog.GetCategoriesAsync(cancellationToken);
        var match = categories.FirstOrDefault(item => item.CategoryId.Equals(category, StringComparison.OrdinalIgnoreCase) ||
            item.Name.Equals(category, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : new CatalogAttributeContext(match.CategoryId, match.Name,
            await catalog.GetAttributeOptionsAsync(match.CategoryId, cancellationToken));
    }

    internal Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken) =>
        catalog.GetCategoriesAsync(cancellationToken);

    internal Task<IReadOnlyList<ProductSummaryDto>> ReadProductsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken) =>
        catalog.LoadSummariesAsync(ids, cancellationToken);

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ToolArguments.Read<SearchArgs>(arguments);
        if (args is null || args.Query?.Length > ProductListQuery.MaxQueryLength ||
            (string.IsNullOrWhiteSpace(args.Query) && string.IsNullOrWhiteSpace(args.Category) && string.IsNullOrWhiteSpace(args.Brand)) ||
            args.Category?.Length > 80 || args.Brand?.Length > 80 || args.ExcludeBrand?.Length > 80 || args.MinPrice < 0 || args.MaxPrice < 0 ||
            args.MinPrice > args.MaxPrice || args.Limit is < 1 or > 5 || args.SpecFilters is { Count: > 5 } ||
            args.Sort is not (null or "relevance" or "price_asc" or "price_desc"))
        {
            return ToolResult.Rejected("Provide a query, category, or brand, a non-negative price range and a valid sort and limit.");
        }

        string? categoryId = null;
        if (!string.IsNullOrWhiteSpace(args.Category))
        {
            categoryId = await catalog.ResolveCategoryAsync(args.Category.Trim(), cancellationToken);
            if (categoryId is null)
            {
                var categories = await catalog.GetCategoriesAsync(cancellationToken);
                return ToolResult.Rejected($"Unknown category. Valid categories: {string.Join(", ", categories.Select(c => c.Name))}.");
            }
        }

        string? brandId = null;
        if (!string.IsNullOrWhiteSpace(args.Brand))
        {
            brandId = await catalog.ResolveBrandAsync(args.Brand.Trim(), cancellationToken);
            if (brandId is null)
            {
                return ToolResult.Rejected("Unknown brand. Use an exact catalog brand name or omit the brand filter.", UnknownBrand);
            }
        }

        string? excludedBrandId = null;
        if (!string.IsNullOrWhiteSpace(args.ExcludeBrand))
        {
            excludedBrandId = await catalog.ResolveBrandAsync(args.ExcludeBrand.Trim(), cancellationToken);
            if (excludedBrandId is null)
            {
                return ToolResult.Rejected("Unknown excluded brand. Use an exact catalog brand name.");
            }
        }

        var specs = new List<ProductSpecFilter>();
        if (args.SpecFilters is { Count: > 0 })
        {
            var names = await catalog.GetSpecNamesAsync(categoryId, cancellationToken);
            foreach (var spec in args.SpecFilters)
            {
                if (spec is null || string.IsNullOrWhiteSpace(spec.Name) || spec.Name.Length > 80 ||
                    spec.Value?.Length > 80 || spec.Min > spec.Max ||
                    (string.IsNullOrWhiteSpace(spec.Value) == (spec.Min is null && spec.Max is null)))
                {
                    return ToolResult.Rejected("Each spec needs a name and either a text value or numeric bounds.");
                }

                var name = names.Find(n => n.Equals(spec.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (name is null)
                {
                    return ToolResult.Rejected($"Unknown specification. Valid names include: {string.Join(", ", names.Take(30))}.");
                }

                var textValue = string.IsNullOrWhiteSpace(spec.Value) ? null : spec.Value.Trim();
                specs.Add(new ProductSpecFilter(name, textValue, spec.Min, spec.Max));
            }
        }

        var limit = args.Limit ?? 5;
        var inStockOnly = args.InStockOnly ?? true;
        var text = string.IsNullOrWhiteSpace(args.Query) ? null : args.Query.Trim();
        var sort = args.Sort switch
        {
            "price_asc" => ProductSort.PriceAsc,
            "price_desc" => ProductSort.PriceDesc,
            _ => ProductSort.Relevance,
        };
        var filter = new ProductFilter(text, categoryId, brandId, args.MinPrice, args.MaxPrice, inStockOnly, specs, excludedBrandId);
        // El ranking semántico ordena candidatos, pero no prueba que coincidan con términos exigidos.
        var result = await catalog.SearchAsync(filter, sort, 1, limit, cancellationToken, context.Provider,
            useSemantic: sort == ProductSort.Relevance);
        var products = result.Page.Items;
        return new ToolResult(new
        {
            products = products.Select(ToolArguments.ProductFacts),
            result.SearchMode,
            hint = products.Count == 0 ? "No matches. Ask which constraint can be relaxed." : null,
        }, products, $"{products.Count} matches ({result.SearchMode})",
            new CatalogSearchMemory(categoryId, brandId, excludedBrandId,
                args.MinPrice, args.MaxPrice, limit, inStockOnly, args.Sort, [.. specs]));
    }

}
