using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using MercaNova.Api.Assistant.Tools;

namespace MercaNova.Api.Assistant;

internal sealed partial record LaptopSearchPlan(
    bool? Search, string? Brand, string? ExcludeBrand, decimal? MinPrice, decimal? MaxPrice, int? Limit, string? Sort)
{
    public static ChatResponseFormat Format { get; } = ChatResponseFormat.ForJsonSchema(
        ToolArguments.Declare("laptop_search_plan", "Filtros de catálogo", """
        {"type":"object","properties":{
          "search":{"type":"boolean"},
          "brand":{"type":"string"},"excludeBrand":{"type":"string"},
          "minPrice":{"type":"number"},"maxPrice":{"type":"number"},
          "limit":{"type":"integer"},"sort":{"type":"string","enum":["price_asc","price_desc","relevance"]}
        },"required":["search"],"additionalProperties":false}
        """).JsonSchema, "laptop_search_plan");

    public const string Instructions = """
        Extraé filtros explícitos del mensaje para buscar notebooks en stock. Devolvé solo JSON.
        search=true para pedidos de listado o recomendación que se resuelven con tamaño de pantalla, marca y precio.
        Si pide comparar, agregar al carrito, o exige otras características, usá search=false.
        Omití los campos que no se pidieron. El tamaño de pantalla ya se extrae por separado.
        «que no sean X» o «sin marca X» se registra en excludeBrand, nunca en brand.
        «entre X y Y dólares» significa minPrice=X y maxPrice=Y. «hasta X» significa maxPrice=X.
        La cantidad a recomendar va en limit; nunca copies allí las pulgadas o el importe. El límite es cinco.
        «son muy caras» o «más barata» indica sort=price_asc; sin pedido de orden, omití sort.
        Ejemplo: «Son muy caras, recomendame 3 notebooks de 15 pulgadas que no sean Meridian»
        se interpreta como {"search":true,"excludeBrand":"Meridian","limit":3,"sort":"price_asc"}.
        """;

    public static decimal? RequestedSize(string text)
    {
        if (!Laptop().IsMatch(text) || OtherAction().IsMatch(text))
        {
            return null;
        }

        var sizes = Size().Matches(text);
        return sizes.Count == 1 &&
            decimal.TryParse(sizes[0].Groups["value"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null;
    }

    public Dictionary<string, object?> SearchArguments(decimal size) => new()
    {
        ["category"] = "Laptops",
        ["brand"] = Brand,
        ["excludeBrand"] = ExcludeBrand,
        ["minPrice"] = MinPrice,
        ["maxPrice"] = MaxPrice,
        ["limit"] = Limit is { } limit ? Math.Min(limit, 5) : null,
        ["sort"] = Sort,
        ["specFilters"] = new[] { new { name = "Screen Size", min = size, max = size } },
    };

    public static LaptopSearchPlan? ExplicitFilters(string text)
    {
        var exclusion = Exclusion().Match(text);
        if (exclusion.Success)
        {
            return new LaptopSearchPlan(true, null, exclusion.Groups["brand"].Value, null, null,
                int.Parse(exclusion.Groups["limit"].Value, CultureInfo.InvariantCulture),
                exclusion.Groups["cheaper"].Success ? "price_asc" : null);
        }

        var budget = Budget().Match(text);
        if (budget.Success &&
            decimal.TryParse(budget.Groups["min"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var min) &&
            decimal.TryParse(budget.Groups["max"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var max))
        {
            return new LaptopSearchPlan(true, null, null, min, max, null, "price_asc");
        }

        return null;
    }

    [GeneratedRegex(@"\b(?:laptops?|notebooks?|port[aá]tiles?|port[aá]til)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Laptop();

    [GeneratedRegex(@"\b(?:compar\w+|carrito|agreg\w+|a[ñn]ad\w+|detalle\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherAction();

    [GeneratedRegex(@"\bde\s+(?<value>[0-9]{1,2}(?:[.,][0-9]+)?)\s*pulgadas?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Size();

    // Los patrones cubren el mensaje entero para no descartar condiciones que todavía requieren el loop.
    [GeneratedRegex(@"^\s*(?:(?<cheaper>son\s+muy\s+caras)\s*[,.;]\s*)?recomend[aá]me\s+(?<limit>[1-9][0-9]?)\s+(?:laptops?|notebooks?)\s+de\s+[0-9]{1,2}(?:[.,][0-9]+)?\s*pulgadas?\s+que\s+no\s+sean\s+(?<brand>[\p{L}\p{N}-]+)[.!?\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Exclusion();

    [GeneratedRegex(@"^\s*(?:laptops?|notebooks?)\s+de\s+[0-9]{1,2}(?:[.,][0-9]+)?\s*pulgadas?\s+(?:de\s+precio\s+)?entre\s+(?<min>[0-9]+)\s+y\s+(?<max>[0-9]+)\s+(?:d[oó]lares|usd)[.!?\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Budget();
}
