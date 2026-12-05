using System.Text.RegularExpressions;

namespace MercaNova.Api.Assistant;

internal sealed partial record CartEditRequest(string Operation, string Name, int? Quantity)
{
    public static bool ReferencesLastAddition(string text) =>
        RemoveVerb().Match(text) is { Success: true } match && LastAddedUnit().IsMatch(match.Groups["name"].Value);

    public static CartEditRequest? Read(string text, string? lastAddedProductId = null)
    {
        var set = SetCount().Match(text);
        if (!set.Success)
        {
            set = ChangeTo().Match(text);
        }
        if (set.Success)
        {
            return Create("set", set.Groups["name"].Value, CartQuantity.Read(set.Groups["count"].Value));
        }

        var remove = RemoveVerb().Match(text);
        if (!remove.Success)
        {
            return null;
        }

        var target = remove.Groups["name"].Value.Trim();
        if (LastAddedUnit().IsMatch(target))
        {
            return lastAddedProductId is null ? null : new CartEditRequest("decrease", lastAddedProductId, 1);
        }

        var units = SubtractCount().Match(target);
        if (units.Success)
        {
            return Create("decrease", units.Groups["name"].Value, CartQuantity.Read(units.Groups["count"].Value));
        }

        return remove.Groups["subtractOnly"].Success ? null : Create("remove", target, null);
    }

    private static CartEditRequest? Create(string operation, string target, int? quantity)
    {
        var name = CartSuffix().Replace(target.Trim(' ', '.', '?', '!', ','), "").Trim();
        if (!ComparisonMemory.IsPositionSelection(name))
        {
            name = ShoppingRequest.ProductName(name);
        }

        return name.Length is >= 1 and <= 120 ? new CartEditRequest(operation, name, quantity) : null;
    }

    [GeneratedRegex(@"^\s*(?:quiero|necesito|dej[aá](?:me)?|pon[eé](?:me)?|fij[aá])\s+(?<count>" + CartQuantity.NumberPattern + @")\s+(?:unidad(?:es)?\s+)?(?:de|del)\s+(?<name>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetCount();

    [GeneratedRegex(@"^\s*(?:(?:quiero|necesito|pod[eé]s|puedes)\s+)?(?:cambiar|cambi[aá]|actualizar|actualiz[aá]|ajustar|ajust[aá])\s+(?:(?:la\s+)?cantidad\s+(?:de|del)\s+)?(?<name>.+?)\s+a\s+(?<count>" + CartQuantity.NumberPattern + @")(?:\s+unidad(?:es)?)?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChangeTo();

    [GeneratedRegex(@"^\s*¿?\s*(?:(?:quiero|necesito|pod[eé]s|puedes)\s+)?(?:quit(?:ar|[aá](?:me)?)|elimin(?:ar|[aá](?:me)?)|sac(?:ar|[aá](?:me)?)|borr(?:ar|[aá](?:me)?)|(?<subtractOnly>rest(?:ar|[aá](?:me)?)))\s+(?<name>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemoveVerb();

    [GeneratedRegex(@"^(?:la|una)\s+unidad\s+que\s+(?:reci[eé]n\s+)?(?:agregaste|a[nñ]adiste|sumaste)(?:\s+(?:reci[eé]n|al\s+carrito))?[.!?\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LastAddedUnit();

    [GeneratedRegex(@"^(?<count>" + CartQuantity.NumberPattern + @")\s+(?:unidad(?:es)?\s+)?(?:de|del)\s+(?<name>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubtractCount();

    [GeneratedRegex(@"\s+(?:del|de\s+mi|en\s+(?:el|mi))\s+carrito$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CartSuffix();
}
