using System.Globalization;
using System.Text.RegularExpressions;
using MercaNova.Api.Assistant.Tools;
using MercaNova.Api.Catalog;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant;

internal sealed partial record AgentOutput(string? Message, List<string>? ProductIds, string? ClarificationQuestion,
    bool? Comparison, string? NextAction = null)
{
    public const string Name = "respond";
    public static AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(Name,
        "End the turn with a grounded Spanish response. Include only product IDs from tool results in this turn. Set comparison to true only to show the table just returned by compare_products. Use clarificationQuestion only when one answer from the user is needed.",
        """
        {"type":"object","required":["message","productIds"],"properties":{
        "message":{"type":"string","minLength":1,"maxLength":2000},
        "productIds":{"type":"array","maxItems":10,"items":{"type":"string"}},
        "clarificationQuestion":{"type":"string","maxLength":300},"comparison":{"type":"boolean"},
        "nextAction":{"type":"string","enum":["cart","checkout"]}}}
        """);

    internal bool HasValidShape =>
        Message is { Length: > 0 and <= 2000 } && !string.IsNullOrWhiteSpace(Message) &&
        ProductIds is { Count: <= 10 } && ClarificationQuestion?.Length is not > 300 &&
        NextAction is null or "cart" or "checkout";

    public bool IsGrounded(IReadOnlyDictionary<string, ProductSummaryDto> products, IReadOnlySet<decimal> prices, ComparisonDto? comparison) =>
        HasValidShape && ProductIds!.All(id => ToolArguments.ValidId(id) && products.ContainsKey(id)) &&
        (Comparison != true || comparison is not null) &&
        GroundedText(Message!, products, prices) && GroundedText(ClarificationQuestion ?? string.Empty, products, prices);

    public IReadOnlyList<ProductSummaryDto> SelectProducts(IReadOnlyDictionary<string, ProductSummaryDto> verified) =>
        (ProductIds ?? []).Where(id => ToolArguments.ValidId(id) && verified.ContainsKey(id))
            .Distinct().Take(10).Select(id => verified[id]).ToArray();

    private static bool GroundedText(string text, IReadOnlyDictionary<string, ProductSummaryDto> products, IReadOnlySet<decimal> prices) =>
        ProductIdPattern().Matches(text).All(match => products.ContainsKey(match.Value)) &&
        UsdAmount().Matches(text).All(match => VerifiedPrice(match, prices));

    private static bool VerifiedPrice(Match match, IReadOnlySet<decimal> prices)
    {
        var raw = match.Groups["value"].Value.Replace(" ", "", StringComparison.Ordinal)
            .Replace("\u00A0", "", StringComparison.Ordinal).Replace('−', '-');
        var comma = raw.LastIndexOf(',');
        var dot = raw.LastIndexOf('.');
        // En español suele aparecer 1.234,56 y en inglés 1,234.56.
        var decimalSeparator = Math.Max(comma, dot);
        var currencyDecimals = decimalSeparator >= 0 && raw.Length - decimalSeparator - 1 is 1 or 2;
        var digits = currencyDecimals
            ? raw[..decimalSeparator].Replace(",", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal)
                + "." + raw[(decimalSeparator + 1)..]
            : raw.Replace(",", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal);
        return decimal.TryParse(digits, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var price) && prices.Contains(price);
    }

    [GeneratedRegex(@"\bMN-[A-Z0-9]+-[0-9]+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductIdPattern();

    [GeneratedRegex(@"(?:(?:\bUSD\b|US\$|U\$S|\$)\s*(?<value>[+−-]?[ ]*[0-9]+(?:[.,][0-9]+|[ \u00A0][0-9]{3}\b)*)|(?<![0-9.,])(?<value>[+−-]?[ ]*[0-9]+(?:[.,][0-9]+|[ \u00A0][0-9]{3}\b)*)\s*USD\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsdAmount();
}
