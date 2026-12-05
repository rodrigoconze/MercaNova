using MercaNova.Api.Cart;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed class EditCartItemTool(CartService cart) : IAssistantTool
{
    internal const string Name = "edit_cart_item";
    private sealed record EditArgs(string? ProductId, string? Operation, int? Quantity);

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Apply one explicit edit to the verified product in the current session's cart. Set replaces the total or adds a missing line; decrease subtracts units; remove deletes the entire line and takes no quantity.",
        """
        {"type":"object","required":["productId","operation"],"additionalProperties":false,"properties":{
          "productId":{"type":"string","minLength":1,"maxLength":80},
          "operation":{"type":"string","enum":["set","decrease","remove"]},
          "quantity":{"type":"integer","minimum":1,"maximum":10}}}
        """);

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context,
        CancellationToken cancellationToken)
    {
        var args = ToolArguments.Read<EditArgs>(arguments);
        if (!ToolArguments.ValidId(args?.ProductId) || args?.Operation is not ("set" or "decrease" or "remove") ||
            (args.Operation == "remove" ? args.Quantity is not null : args.Quantity is not (>= 1 and <= 10)))
        {
            return ToolResult.Rejected("Provide a product ID and a valid cart edit.");
        }

        if (context.CartChanged || args.ProductId != context.RequestedProductId ||
            CartEditRequest.Read(context.UserText, context.LastAddedProductId) is not { } request ||
            args.Operation != request.Operation || args.Quantity != request.Quantity)
        {
            return ToolResult.Rejected("The cart edit must match the explicit request and its verified product.", "cart_permission");
        }

        var id = args.ProductId!;
        var result = args.Operation switch
        {
            "set" => await cart.SetQuantityAsync(context.SessionId, id, args.Quantity!.Value, cancellationToken),
            "decrease" => await cart.DecreaseQuantityAsync(context.SessionId, id, args.Quantity!.Value, cancellationToken),
            _ => await cart.RemoveItemAsync(context.SessionId, id, cancellationToken),
        };
        if (result.Value is not { } updated)
        {
            return ToolResult.CartRejected(result.Error!);
        }

        var line = updated.Lines.FirstOrDefault(item => item.Product.ProductId == id);
        var remaining = line?.Quantity ?? 0;
        return new ToolResult(new { productId = id, quantity = remaining, updated.ItemCount },
            line is null ? [] : [line.Product], "Cart item edited", new { productId = id, args.Operation, args.Quantity, remaining },
            Cart: updated);
    }

}
