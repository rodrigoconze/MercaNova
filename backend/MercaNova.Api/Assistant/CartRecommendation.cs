using System.Globalization;
using System.Text.RegularExpressions;

namespace MercaNova.Api.Assistant;

internal static partial class CartRecommendation
{
    public static string? FromUnspecifiedAdd(string text)
    {
        var match = AddCategory().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var candidate = match.Groups["query"].Value;
        return ExactFilters(WithoutPesoSuffix(candidate)) is not null ? candidate : null;
    }

    public static string WithoutPesoSuffix(string text) => PesoSuffix().Replace(text, "").Trim();

    public static bool MentionsPesos(string text) => PesoAmount().IsMatch(text);

    public static string? FromBudgetSearch(string text)
    {
        var candidate = SearchPrefix().Replace(text.Trim(), "");
        var filters = ExactFilters(WithoutPesoSuffix(candidate));
        return filters is not null && (filters.ContainsKey("minPrice") || filters.ContainsKey("maxPrice"))
            ? candidate : null;
    }

    public static bool ConfirmedUsd(string text) => UsdAnswer().IsMatch(text);

    [GeneratedRegex(@"^\s*(?:(?:quiero|necesito)\s+agregar|agreg[aá]|a[nñ]ad[iíe])\s+(?:(?:una?|unas?|unos)\s+)?(?<query>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddCategory();

    [GeneratedRegex(@"\s+(?:pesos?(?:\s+uruguayos?)?|uyu)[.?!\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PesoSuffix();

    [GeneratedRegex(@"\b[0-9]+(?:[.,][0-9]+)*\s+(?:pesos?|uyu)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PesoAmount();

    [GeneratedRegex(@"^\s*(?:(?:quiero|necesito|busco|mostr[aá]me|recomend[aá]me)\s+)?(?:(?:un|una|unos|unas)\s+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SearchPrefix();

    [GeneratedRegex(@"^\s*(?:s[ií][,.]?\s*)?(?:en\s+)?(?:usd|d[oó]lares)[.!?\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsdAnswer();

    public static Dictionary<string, object?>? ExactFilters(string query)
    {
        if (CatalogAttributeContext.CategoryMention(query, entireMessage: true) is { } categoryOnly)
        {
            return new Dictionary<string, object?> { ["category"] = categoryOnly };
        }

        var range = PriceRange().Match(query);
        if (!range.Success && CatalogSearchPlan.ReadBudgetSuffix(query, requirePriceContext: false) is { } budget &&
            CatalogAttributeContext.CategoryMention(budget.Prefix, entireMessage: true) is { } budgetCategory)
        {
            return new Dictionary<string, object?>
            {
                ["category"] = budgetCategory,
                [budget.Upper ? "maxPrice" : "minPrice"] = budget.Amount,
            };
        }

        if (!range.Success || CatalogAttributeContext.CategoryMention(range.Groups["category"].Value, entireMessage: true) is not { } category ||
            !ReadMoney(range.Groups["min"].Value, out var min) || !ReadMoney(range.Groups["max"].Value, out var max))
        {
            return null;
        }

        if (!range.Groups["inclusive"].Success)
        {
            min += 0.01m;
            max -= 0.01m;
        }

        return new Dictionary<string, object?> { ["category"] = category, ["minPrice"] = min, ["maxPrice"] = max };
    }

    private static bool ReadMoney(string text, out decimal amount) =>
        decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);

    [GeneratedRegex(@"^\s*(?<category>[\p{L}\s]+?)\s+(?:de\s+precio\s+|de\s+)?(?:(?<inclusive>entre)|(?:m[aá]s|mayor(?:es)?)\s+(?:de|a))\s+\$?\s*(?<min>[0-9]{1,8}(?:[.,][0-9]{1,2})?)\s+y\s+(?(inclusive)|(?:menos|menor(?:es)?)\s+(?:de|a)\s+)\$?\s*(?<max>[0-9]{1,8}(?:[.,][0-9]{1,2})?)(?:\s+(?:usd|d[oó]lares))?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PriceRange();
}
