using MercaNova.Api.Catalog;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed class GetProductDetailsTool(CatalogService catalog) : IAssistantTool
{
    internal const string Name = "get_product_details";
    private sealed record DetailArgs(string? ProductId);

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Get current price and availability, specifications, warranty, alternatives and accessories for an active product ID.",
        """{"type":"object","required":["productId"],"properties":{"productId":{"type":"string","minLength":1,"maxLength":80}}}""");

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ToolArguments.Read<DetailArgs>(arguments);
        if (!ToolArguments.ValidId(args?.ProductId))
        {
            return ToolResult.Rejected("Provide one productId from the catalog.");
        }

        var id = args!.ProductId!;
        var result = await catalog.GetProductAsync(id, cancellationToken);
        if (result.Value is not { } product)
        {
            return ToolResult.Rejected("That product is not available in the catalog.", "product_not_found");
        }

        var summaries = await catalog.LoadSummariesAsync([id], cancellationToken);
        if (summaries.Count == 0)
        {
            return ToolResult.Rejected("That product is not available in the catalog.", "product_not_found");
        }

        var summary = summaries[0];
        var related = product.Alternatives.Concat(product.Accessories);
        return new ToolResult(new
        {
            product = ToolArguments.ProductFacts(summary),
            product.Description, product.RecommendedFor, product.NotRecommendedFor, product.Specs,
            product.WarrantyMonths, product.ReturnDays,
            alternatives = product.Alternatives.Select(ToolArguments.ProductFacts),
            accessories = product.Accessories.Select(ToolArguments.ProductFacts),
        }, [summary, .. related], "Product details found", new { productId = id }, Specifications: product.Specs);
    }
}
