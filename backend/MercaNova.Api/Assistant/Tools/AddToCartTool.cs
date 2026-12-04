using System.Text.RegularExpressions;
using MercaNova.Api.Cart;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed partial class AddToCartTool(CartService cart) : IAssistantTool
{
    internal const string Name = "add_to_cart";
    private sealed record AddArgs(string? ProductId, int? Quantity);

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Add one previously verified product to the current session's cart only after a direct request to add it. This tool cannot create orders.",
        """
        {"type":"object","required":["productId","quantity"],"properties":{
          "productId":{"type":"string","minLength":1,"maxLength":80},
          "quantity":{"type":"integer","minimum":1,"maximum":10}}}
        """);

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ToolArguments.Read<AddArgs>(arguments);
        if (!ToolArguments.ValidId(args?.ProductId) || args?.Quantity is not (>= 1 and <= 10))
        {
            return ToolResult.Rejected("Provide a product ID and quantity between 1 and 10.");
        }

        if (!IsExplicitRequest(context.UserText) || context.CartChanged)
        {
            return ToolResult.Rejected("The cart needs an explicit add request. Only one cart change is allowed per turn.", "cart_permission");
        }

        var productId = args!.ProductId!;
        if (!context.Products.ContainsKey(productId))
        {
            return ToolResult.Rejected("Verify this product with a catalog tool in the current turn before adding it.", "unverified_product");
        }

        var result = await cart.AddItemAsync(context.SessionId, new AddCartItemRequest(productId, args.Quantity), cancellationToken);
        if (result.Value is not { } updated)
        {
            return ToolResult.Rejected(result.Error!.Detail ?? result.Error.Title, result.Error.Code);
        }

        var line = updated.Lines.FirstOrDefault(item => item.Product.ProductId == productId);
        return new ToolResult(new { added = args.Quantity, itemCount = updated.ItemCount, productId },
            line is null ? [] : [line.Product], "Cart item added", new { productId, args.Quantity }, Cart: updated);
    }

    internal static bool IsExplicitRequest(string text) =>
        AddCommand().IsMatch(text.Trim()) && !Negation().IsMatch(text) &&
        (CartTarget().IsMatch(text) || ProductReferenceTarget().IsMatch(text));

    [GeneratedRegex(@"^(?:(?:por favor|please)[, ]+)?(?:agreg[aá](?:me|lo|la)?|agregue|añad[eéí](?:me|lo|la)?|sum[aá](?:me|lo|la)?|pon[eé](?:me|lo|la)?|add)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddCommand();

    [GeneratedRegex(@"\b(?:al carrito|a mi carrito|to (?:my |the )?cart)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CartTarget();

    [GeneratedRegex(@"\b(?:ese|esa|este|esta|el (?:primero|segundo|tercero|cuarto)|it|the (?:first|second|third|fourth)|MN-[A-Z0-9]+-[0-9]+)\s*(?:por favor|please)?[.!\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductReferenceTarget();

    [GeneratedRegex(@"\b(?:no|nunca|jamás|never|not)\s+(?:(?:lo|la|los|las|me)\s+)?(?:agreg\w*|añad\w*|sum\w*|pon\w*|add)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Negation();
}
