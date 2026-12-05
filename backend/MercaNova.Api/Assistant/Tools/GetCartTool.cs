using MercaNova.Api.Cart;
using MercaNova.Api.Common;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed class GetCartTool(CartService cart) : IAssistantTool
{
    internal const string Name = "get_cart";

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Read the current session's cart, subtotal and line issues. Use for cart questions or before guiding the user to checkout.",
        """{"type":"object","properties":{},"additionalProperties":false}""");

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context,
        CancellationToken cancellationToken)
    {
        if (arguments is { Count: > 0 })
        {
            return ToolResult.Rejected("This tool takes no arguments.");
        }

        var snapshot = await cart.GetCartAsync(context.SessionId, cancellationToken);
        return new ToolResult(new
        {
            snapshot.ItemCount,
            snapshot.Subtotal,
            snapshot.Currency,
            lines = snapshot.Lines.Where(line => line.Issue != ErrorCodes.ProductInactive).Select(line => new
            {
                line.Product.ProductId, line.Product.Name, line.Quantity, line.UnitPrice, line.LineTotal,
                line.Product.Availability, line.Issue,
            }),
        }, [], "Cart read", new { snapshot.ItemCount, HasIssues = snapshot.Lines.Any(line => line.Issue is not null) },
            CartView: snapshot);
    }
}
