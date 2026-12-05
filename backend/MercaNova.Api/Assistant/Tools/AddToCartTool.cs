using System.Text.RegularExpressions;
using MercaNova.Api.Cart;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed partial class AddToCartTool(CartService cart) : IAssistantTool
{
    internal const string Name = "add_to_cart";
    private sealed record AddArgs(string? ProductId, int? Quantity);

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Increase the quantity of one verified product in the current cart on an explicit add request. Quantity is the number of units to add, not the final total.",
        """
        {"type":"object","required":["productId","quantity"],"additionalProperties":false,"properties":{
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
        if (context.RequestedProductId is { } requestedId && productId != requestedId)
        {
            return ToolResult.Rejected("Add only the product referenced in the request.", "product_mismatch");
        }

        if (!context.Products.ContainsKey(productId))
        {
            return ToolResult.Rejected("Verify this product with a catalog tool in the current turn before adding it.", "unverified_product");
        }

        var result = await cart.AddItemAsync(context.SessionId, new AddCartItemRequest(productId, args.Quantity), cancellationToken);
        if (result.Value is not { } updated)
        {
            return ToolResult.CartRejected(result.Error!);
        }

        var line = updated.Lines.FirstOrDefault(item => item.Product.ProductId == productId);
        return new ToolResult(new { added = args.Quantity, itemCount = updated.ItemCount, productId },
            line is null ? [] : [line.Product], "Cart item added", new { productId, args.Quantity }, Cart: updated);
    }

    internal static bool IsExplicitRequest(string text) =>
        AddCommand().IsMatch(text.Trim()) && !Negation().IsMatch(text) &&
        (CartTarget().IsMatch(text) || ProductReferenceTarget().IsMatch(text) ||
            UnitsPrefix().IsMatch(AddCommand().Replace(text, "", 1).Trim()));

    internal static (string Name, int Quantity)? ReadNamedRequest(string text)
    {
        if (!IsExplicitRequest(text))
        {
            return null;
        }

        var target = CartTarget().Replace(AddCommand().Replace(text, "", 1), "")
            .Trim(' ', '.', '?', '!', ',');
        var quantity = 1;
        var number = QuantityPrefix().Match(target);
        if (number.Success)
        {
            quantity = CartQuantity.Read(number.Groups["quantity"].Value);
            target = target[number.Length..];
        }

        return (ComparisonMemory.IsPositionSelection(target) ? target : ShoppingRequest.ProductName(target), quantity);
    }

    internal static string? ResumeRequest(string text, int quantity)
    {
        var choice = ProductClarification().Match(text);
        var reference = choice.Success ? choice.Groups["name"].Value.Trim(' ', '.', '?', '!') : text.Trim();
        var isCode = ComparisonMemory.IsCodeSelection(reference);
        if (reference.Length is < 1 or > 120 ||
            (!choice.Success && !isCode && !ComparisonMemory.IsPositionSelection(reference)))
        {
            return null;
        }

        if (isCode)
        {
            reference = ComparisonMemory.SelectionName(reference);
        }
        return $"Agregá {quantity} unidades de {reference} al carrito";
    }

    [GeneratedRegex(@"^\s*(?:de\s+(?:este|ese)\s+producto|me\s+refiero\s+a|el\s+producto\s+es)\s*:?\s+(?<name>[^\r\n]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductClarification();

    private const string ExplicitUnits = @"(?<quantity>" + CartQuantity.NumberPattern +
        @")\s+(?:unidad(?:es)?(?:\s+m[aá]s)?|m[aá]s)\s+del?\s+";

    [GeneratedRegex("^" + ExplicitUnits, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnitsPrefix();

    [GeneratedRegex("^(?:" + ExplicitUnits + @"|(?<quantity>[0-9]+)\s+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuantityPrefix();

    [GeneratedRegex(@"^\s*¿?(?:(?:por favor|please)[, ]+)?(?:(?:quiero|necesito|pod[eé]s|puedes)\s+(?:agregar|añadir|sumar|poner)|agreg[aá](?:me|lo|la)?|agregue|añad[eéí](?:me|lo|la)?|sum[aá](?:me|lo|la)?|pon[eé](?:me|lo|la)?|add)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddCommand();

    [GeneratedRegex(@"\b(?:al carrito|a mi carrito|to (?:my |the )?cart)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CartTarget();

    [GeneratedRegex(@"\b(?:ese|esa|este|esta|(?:el|la)\s+(?:" + ComparisonMemory.Ordinal + @")(?:\s+(?:" +
        ComparisonMemory.ChoiceNoun + @"))?|it|the (?:first|second|third|fourth|fifth)|MN-[A-Z0-9]+-[0-9]+)\s*(?:por favor|please)?[.!\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductReferenceTarget();

    [GeneratedRegex(@"\b(?:no|nunca|jamás|never|not)\s+(?:(?:lo|la|los|las|me)\s+)?(?:agreg\w*|añad\w*|sum\w*|pon\w*|add)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Negation();
}
