using System.Text.RegularExpressions;
using MercaNova.Api.Cart;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal sealed partial class UndoCartChangeTool(CartService cart) : IAssistantTool
{
    public const string Name = "undo_cart_change";

    public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "Undo the last successful cart edit in this chat only when the user explicitly requests it.",
        """{"type":"object","properties":{},"additionalProperties":false}""");

    internal static bool IsExplicitRequest(string text) => UndoRequest().IsMatch(text.Trim());

    public async Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context,
        CancellationToken cancellationToken)
    {
        if (arguments is { Count: > 0 } || context.CartChanged || !IsExplicitRequest(context.UserText))
        {
            return ToolResult.Rejected("Undo requires an explicit request and no arguments.", "cart_permission");
        }

        if (context.UndoChange is not { } change)
        {
            const string message = "No hay un cambio reciente del carrito para deshacer en este chat.";
            return ToolResult.Rejected(message, "no_cart_change_to_undo") with { UserError = message };
        }

        var result = await cart.UndoAsync(context.SessionId, change, cancellationToken);
        if (result.Value is not { } updated)
        {
            return ToolResult.CartRejected(result.Error!);
        }

        return new ToolResult(new { updated.ItemCount }, [], "Cart change undone",
            new { change.ProductId, restoredQuantity = change.BeforeQuantity }, Cart: updated);
    }

    [GeneratedRegex(
        @"^¿?\s*(?:me arrepent[ií][,.]?\s+)?(?:(?:quiero|pod[eé]s)\s+)?(?:(?:deshac[eé](?:lo|r)?|deshaz(?:lo)?|revert[ií](?:r)?)\s*(?:(?:el [uú]ltimo cambio|la [uú]ltima acci[oó]n|lo [uú]ltimo(?: que hiciste)?|ese cambio|lo que acab[aá]s de hacer)(?: (?:del|en el) carrito)?)?|undo)(?:,? por favor)?[.?!]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UndoRequest();
}
