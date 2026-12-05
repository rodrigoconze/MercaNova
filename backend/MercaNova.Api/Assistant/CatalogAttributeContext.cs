using System.Text.RegularExpressions;
using MercaNova.Api.Catalog;

namespace MercaNova.Api.Assistant;

internal sealed partial record CatalogAttributeContext(string CategoryId, string Name, IReadOnlyList<CatalogAttribute> Attributes)
{
    private static readonly (string Name, string Label, string[] Aliases)[] Categories =
    [
        ("Keyboards", "teclados", ["teclado", "keyboard"]),
        ("Laptops", "laptops", ["laptop", "notebook", "portátil", "portatil", "portátiles"]),
        ("Headphones", "auriculares", ["auricular", "headphone", "audífonos", "audifonos"]),
        ("Mice", "ratones", ["mouse", "ratón", "raton", "mice"]),
        ("Monitors", "monitores", ["monitor"]),
        ("Tablets", "tablets", ["tablet", "tableta", "tabletas"]),
        ("Webcams", "cámaras web", ["webcam", "cámara web", "camara web", "camaras web"]),
        ("Printers", "impresoras", ["impresora", "printer"]),
        ("Routers", "routers", ["router", "enrutador", "enrutadores"]),
        ("Speakers", "parlantes", ["speaker", "parlante", "altavoz", "altavoces"]),
        ("External Storage", "almacenamiento externo", ["disco externo", "discos externos"]),
        ("Docking Stations", "bases de conexión", ["docking station", "dock", "docks", "base de conexión"]),
    ];

    public string Label => CategoryLabel(Name);

    public static string CategoryLabel(string name) =>
        Categories.FirstOrDefault(category => category.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Label ?? name;

    public static string? CategoryMention(string text, bool entireMessage = false)
    {
        var terms = string.Join(' ', Terms().Matches(text).Select(match => match.Value.ToLowerInvariant()));
        var matches = Categories.Where(category => category.Aliases.Append(category.Name).Append(category.Label)
            .Any(alias => entireMessage ? terms.Equals(alias, StringComparison.OrdinalIgnoreCase)
                : $" {terms} ".Contains($" {alias} ", StringComparison.OrdinalIgnoreCase))).ToArray();
        return matches.Length == 1 ? matches[0].Name : null;
    }

    public static bool AsksForAttributes(string text) => AttributeQuestion().IsMatch(text);

    public static string? BrowseCategory(string text) =>
        CategoryMention(StockSuffix().Replace(BrowsePrefix().Replace(text, ""), ""), entireMessage: true);

    public Dictionary<string, object?>? MatchFilterPhrase(string text)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        var phrases = AttributeSeparator().Split(text.Trim(' ', '.', '!', '?'));
        foreach (var phrase in phrases)
        {
            var value = AttributePrefix().Replace(phrase.Trim(), "");
            var wireless = value.ToLowerInvariant() switch
            {
                "inalámbrico" or "inalámbrica" or "inalámbricos" or "inalámbricas" or
                "inalambrico" or "inalambrica" or "inalambricos" or "inalambricas" or "wireless" => "Yes",
                "cable" or "cableado" or "cableados" or "wired" => "No",
                _ => null,
            };
            var matches = Attributes.Where(attribute =>
                wireless is not null ? attribute.Name == "Wireless" && attribute.TextValues.Contains(wireless)
                : value is not ("Yes" or "No" or "yes" or "no") &&
                  attribute.TextValues.Contains(value, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || filters.ContainsKey(matches[0].Name))
            {
                return null;
            }

            filters[matches[0].Name] = wireless ?? matches[0].TextValues.First(
                option => option.Equals(value, StringComparison.OrdinalIgnoreCase));
        }

        return new Dictionary<string, object?>
        {
            ["specFilters"] = System.Text.Json.JsonSerializer.SerializeToElement(filters.Select(filter =>
                new { name = filter.Key, value = filter.Value })),
        };
    }

    public string Describe()
    {
        var fields = Attributes.Select(attribute =>
        {
            var label = LabelFor(attribute.Name);
            var values = attribute.TextValues.Select(TranslateValue);
            return attribute.TextValues.Length > 0 ? $"• {label}: {string.Join(", ", values)}"
                : attribute.Unit is not null ? $"• {label} ({attribute.Unit})" : $"• {label}";
        });
        return $"Atributos registrados para {Label}:\n{string.Join('\n', fields)}";
    }

    public static string LabelFor(string name) => name switch
    {
        "Form Factor" => "Formato",
        "Switch Type" => "Tipo de switch",
        "Wireless" => "Conectividad inalámbrica",
        "Backlight" => "Retroiluminación",
        "Battery Life" => "Duración de batería",
        "Layout" => "Distribución de teclas",
        "Hot Swappable" => "Switches intercambiables",
        _ => name,
    };

    public static string TranslateValue(string? value) => value switch
    {
        "Yes" => "sí",
        "No" => "no",
        null or "" => "sin dato",
        _ => value,
    };

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Terms();

    [GeneratedRegex(@"^\s*¿?\s*(?:qu[eé]|cu[aá]les)\s+(?:son\s+)?(?:los\s+|las\s+)?(?:atributos|caracter[ií]sticas|especificaciones)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AttributeQuestion();

    [GeneratedRegex(@"\s+(?:y|con)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AttributeSeparator();

    [GeneratedRegex(@"^(?:con\s+|formato\s+|switch(?:es)?\s+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AttributePrefix();

    [GeneratedRegex(@"^\s*¿?\s*(?:(?:mejor|ahora)\s+)?(?:mostrame|mostr[aá]me|mu[eé]strame|busc[aá]|buscame|quiero\s+ver)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowsePrefix();

    [GeneratedRegex(@"\s+(?:en|con)\s+stock[.!?\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StockSuffix();
}
