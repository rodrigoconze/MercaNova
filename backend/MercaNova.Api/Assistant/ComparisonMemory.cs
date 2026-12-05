using System.Text.RegularExpressions;

namespace MercaNova.Api.Assistant;

internal sealed record ComparisonSlot(string Label, string[] ProductIds);

internal sealed partial record ComparisonMemory(string? Category, string? ProductId, string[]? Options,
    CatalogSearchMemory? Filters = null, ComparisonSlot[]? Slots = null)
{
    public static bool IsOpenRequest(string text) => OpenRequest().IsMatch(text);

    public static bool IsLaptopRequest(string text) => Laptop().IsMatch(text);

    public static bool IsComparisonRequest(string text) => CompareVerb().IsMatch(text);

    public static string ComparisonSubject(string text) => CompareVerb().Replace(text, "").Trim();

    public static string[] SplitTargets(string text) =>
        TargetSeparator().Split(ComparisonSubject(text)).Select(SelectionName).Where(target => target.Length > 0).ToArray();

    public static bool HasComparisonSeparator(string text) => ExplicitSeparator().IsMatch(text);

    public static string[] ExplicitIds(string text) =>
        ProductCode().Matches(text).Select(match => match.Value.ToUpperInvariant()).Distinct().ToArray();

    public static bool IsCodeSelection(string text) => CodeSelection().IsMatch(text);

    public static bool SelectsFirstTwo(string text) => FirstTwo().IsMatch(text);

    public static string SelectionName(string text) => SelectionPrefix().Replace(text, "").Trim(' ', '¿', '?', '¡', '!', '.');

    public static bool IsPositionSelection(string text) => PositionSelection().IsMatch(text);

    internal const string Ordinal = @"primer[oa]?|segund[oa]|tercer[oa]?|cuart[oa]|quint[oa]";
    internal const string ChoiceNoun = @"producto|modelo|opci[oó]n";

    [GeneratedRegex(@"^\s*¿?\s*(?:(?:quiero|necesito|pod[eé]s|puedes)\s+)?(?:comparar|compar[aá]|comparame)(?:\s+(?:(?:dos|unas?|las?|los?)\s+)?(?:productos|modelos|opciones|laptops?|notebooks?|port[aá]tiles?))?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenRequest();

    [GeneratedRegex(@"\b(?:laptops?|notebooks?|port[aá]tiles?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Laptop();

    [GeneratedRegex(@"^\s*¿?\s*(?:(?:quiero|necesito|pod[eé]s|puedes)\s+)?(?:comparar|compar[aá]|comparame)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompareVerb();

    [GeneratedRegex(@"\bMN-[A-Z0-9]+-[0-9]+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductCode();

    [GeneratedRegex(@"^\s*(?:(?:con|y|contra|vs\.?)\s+)?MN-[A-Z0-9]+-[0-9]+[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeSelection();

    [GeneratedRegex(@"^\s*¿?\s*(?:(?:quiero\s+comparar|comparar|compar[aá]|comparame)\s+)?(?:las|los)\s+dos\s+primer[ao]s\s*[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstTwo();

    [GeneratedRegex(@"\s*,\s*|\s+(?:con(?:\s+(?:(?:este|ese|el)\s+)?otr[oa])?|contra|vs\.?|versus|y)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TargetSeparator();

    [GeneratedRegex(@"\s+(?:con\s+(?:(?:este|ese|el)\s+)?otr[oa]|contra|vs\.?|versus)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitSeparator();

    [GeneratedRegex(@"^\s*(?:con(?:\s+(?:(?:este|ese|el)\s+)?otr[oa])?|y|contra|vs\.?|versus)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SelectionPrefix();

    [GeneratedRegex(@"^(?:(?:el|la|del)\s+(?:" + Ordinal + @")(?:\s+(?:" + ChoiceNoun +
        @"))?|(?:" + Ordinal + @")\s+(?:" + ChoiceNoun + @"))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PositionSelection();
}
