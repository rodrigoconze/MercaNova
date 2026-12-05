using System.Globalization;
using MercaNova.Api.Catalog;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed class CompareProductsTool(CatalogService catalog) : IAssistantTool
{
    internal const string Name = "compare_products";
    private sealed record CompareArgs(List<string>? ProductIds);

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Compare 2–4 distinct active product IDs using current catalog data. Missing values are null.",
        """
        {"type":"object","required":["productIds"],"properties":{"productIds":{"type":"array","minItems":2,"maxItems":4,
        "items":{"type":"string","minLength":1,"maxLength":80}}}}
        """);

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var ids = ToolArguments.Read<CompareArgs>(arguments)?.ProductIds;
        if (ids is not { Count: >= 2 and <= 4 } || !ids.All(ToolArguments.ValidId) || ids.Distinct().Count() != ids.Count)
        {
            return ToolResult.Rejected("Provide 2–4 distinct product IDs from the catalog.");
        }

        var products = await catalog.GetComparisonProductsAsync(ids, cancellationToken);
        if (products.Count != ids.Count)
        {
            return ToolResult.Rejected("At least one product is not available in the catalog.", "product_not_found");
        }

        var rows = new List<ComparisonRow>
        {
            new("Precio (USD)", products.Select(p => p.Summary.CurrentPrice.ToString("F2", CultureInfo.InvariantCulture)).ToArray()),
            new("Stock", products.Select(p => p.Summary.Availability.AvailableQty.ToString(CultureInfo.InvariantCulture)).ToArray()),
        };
        var lookup = products.Select(p => p.Specs.ToDictionary(s => s.Name)).ToArray();
        foreach (var name in lookup.SelectMany(specs => specs.Keys).Distinct().Order(StringComparer.Ordinal))
        {
            rows.Add(new ComparisonRow(name, lookup.Select(specs => specs.TryGetValue(name, out var spec)
                ? FormatSpec(spec) : null).ToArray()));
        }

        var comparison = new ComparisonDto(ids, rows);
        var summaries = products.Select(p => p.Summary).ToArray();
        return new ToolResult(new
        {
            comparison,
            products = summaries.Select(ToolArguments.ProductFacts),
            sameCategory = summaries.Select(p => p.Category).Distinct().Count() == 1,
        }, summaries, $"{ids.Count} products compared", new { productIds = ids }, comparison);
    }

    internal static string? FormatSpec(SpecDto spec)
    {
        var value = spec.ValueText ?? spec.ValueNumber?.ToString(CultureInfo.InvariantCulture);
        return value is not null && !string.IsNullOrWhiteSpace(spec.Unit) ? $"{value} {spec.Unit}" : value;
    }
}
