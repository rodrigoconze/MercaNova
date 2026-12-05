using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant;

internal sealed partial record CatalogSearchPlan(string? Action, Dictionary<string, object?>? Filters,
    string? ProductId = null, int? Quantity = null, string[]? ComparisonTargets = null)
{
    public const string Instructions = """
        Interpretá el último mensaje del comprador y devolvé un objeto JSON.
        Si pregunta qué categorías o tipos de productos hay en el catálogo, usá action="categories".
        Si pregunta qué puede hacer en el chat, qué funciones tenés o cómo podés ayudar, usá action="help".
        Si quiere comparar productos, usá action="compare" aunque todavía no haya elegido modelos.
        Si hay una comparación pendiente, un nombre de modelo, código, o posición aislados responden a esa selección.
        Si limita los candidatos de una comparación pendiente por características, enviá action="compare_options"
        con filters.specFilters. Conservá la categoría activa para una respuesta corta. Usá los nombres y valores
        del catálogo que se incluyen como contexto. Enviá solo los filtros nuevos. «Inalámbrico» equivale a Wireless=Yes;
        «con RGB» a Backlight=RGB si la categoría registra ese valor. Omití query cuando ya enviaste filtros exactos.
        En "compare", copiá en comparisonTargets los nombres, códigos o posiciones literalmente del mensaje actual:
        Si el usuario da dos productos unidos por «con», «y» o «contra», incluí ambos aunque omita la palabra «comparar».
        «Atlas Air 14 contra NovaTech Studio 16» → {"action":"compare","comparisonTargets":["Atlas Air 14","NovaTech Studio 16"]}.
        «La primera y la tercera» → {"action":"compare","comparisonTargets":["La primera","la tercera"]}.
        Si cambia el pedido (por ejemplo «mostrame auriculares», «qué stock tiene X», o «qué hay en mi carrito»),
        clasificá la nueva tarea aunque haya una comparación pendiente.
        Si quiere comprar un producto nombrado, buscá el nombre en query. Usá checkout solo si quiere continuar con su carrito.
        Si el mensaje nombra un tipo de producto, usá action="search" con sus propios filtros.
        Usá action="refine" para un ajuste de la búsqueda activa que omite la categoría. Incluí solo
        los filtros nuevos o modificados: el servidor conserva los demás. Si no hay una búsqueda activa,
        una consulta con solo precio requiere preguntar por el tipo de producto.
        «Por menos de 1500» después de buscar laptops con USB-C es {"action":"refine","filters":{"maxPrice":1500}}.
        Si hay un filtro de pantalla activo y una cantidad pequeña sin unidad podría ser pulgadas o USD,
        usá action="clarify_unit". Ejemplo: «menos de 16» → {"action":"clarify_unit"}.
        Usá action="cart" si solo quiere ver qué tiene en el carrito o cuánto suma.
        Usá action="checkout" si quiere continuar con la compra del carrito actual, sin pedir cambiar productos.
        Si consulta exclusivamente stock de un único ID de producto explícito, usá action="stock" y copiá productId.
        Si pide directamente agregar un único ID explícito al carrito, usá action="add" con productId y quantity
        (1 por defecto). También usá action="add" si pide agregar una opción por su posición y el contexto
        incluye el ID resuelto de esa posición. Un ID tiene formato MN-LAP-0021. No inventes IDs ni cantidades.
        «Agregá MN-LAP-0021 al carrito» → {"action":"add","productId":"MN-LAP-0021","quantity":1}.
        «¿Qué stock tiene MN-LAP-0021?» → {"action":"stock","productId":"MN-LAP-0021"}.
        Usá action="agent" si requiere otra aclaración, detalles de un producto, explicación de la
        recomendación, comodidad, una referencia sin ID resuelto, otros cambios en el carrito, o un tema fuera de catálogo.
        «Quiero laptop de 16 pulgadas» es search aunque antes existiera un filtro de precio.
        Para search usá los nombres del catálogo. Notebook, laptop y portátil son Laptops. Auriculares son Headphones.
        Pulgadas de pantalla: specFilters con name="Screen Size" y min y max iguales para una medida exacta.
        Para una laptop con USB-C, el dato verificable es "USB-C Charging" con value="Yes".
        En Headphones, usá "Form Factor" para el tipo y "Wireless" con "Yes" o "No" para conectividad.
        Copiá las marcas explícitas. «Que no sean» o «sin marca X» van en excludeBrand.
        Los importes pertenecen a minPrice o maxPrice; la cantidad de opciones pertenece a limit (máximo 5).
        «Mayores a 1000» indica minPrice. «Que no valga más de 1000» indica maxPrice.
        Para las más baratas usá sort="price_asc". Usá query en inglés solo si aporta criterios adicionales.
        Omití campos que no se desprenden del pedido. El stock disponible es el valor predeterminado.
        Ejemplo: «portátil de 13,3 pulgadas hasta 900 dólares» →
        {"action":"search","filters":{"category":"Laptops","maxPrice":900,"specFilters":[{"name":"Screen Size","min":13.3,"max":13.3}]}}
        Ejemplo: «recomendame 3 laptops de 15 pulgadas que no sean Meridian» →
        {"action":"search","filters":{"category":"Laptops","excludeBrand":"Meridian","limit":3,"specFilters":[{"name":"Screen Size","min":15,"max":15}]}}
        """;

    public static ChatResponseFormat Format(JsonElement filterSchema) =>
        ChatResponseFormat.ForJsonSchema(JsonSerializer.SerializeToElement(new
        {
            type = "object",
            required = new[] { "action" },
            additionalProperties = false,
            properties = new
            {
                action = new { type = "string", @enum = new[] { "search", "refine", "clarify_unit", "stock", "add", "cart", "checkout", "categories", "help", "compare", "compare_options", "agent" } },
                filters = filterSchema,
                productId = new { type = "string", maxLength = 80 },
                quantity = new { type = "integer", minimum = 1, maximum = 10 },
                comparisonTargets = new { type = "array", maxItems = 4, items = new { type = "string", maxLength = 120 } },
            },
        }), "catalog_search_plan");

    public static string? ResolveProduct(string text, IReadOnlyList<string>? latestProducts)
    {
        var ids = ProductIdPattern().Matches(text);
        if (ids.Count > 0)
        {
            return ids.Count == 1 ? ids[0].Value.ToUpperInvariant() : null;
        }

        var references = ProductPosition().Matches(text);
        if (references.Count == 0 && ComparisonMemory.IsPositionSelection(text))
        {
            references = ProductPosition().Matches($"el {text}");
        }
        if (latestProducts is null || references.Count != 1)
        {
            return null;
        }

        var position = references[0].Groups["position"].Value.ToLowerInvariant() switch
        {
            "primer" or "primero" or "primera" => 0,
            "segundo" or "segunda" => 1,
            "tercer" or "tercero" or "tercera" => 2,
            "cuarto" or "cuarta" => 3,
            "quinto" or "quinta" => 4,
            _ => -1,
        };
        return position >= 0 && position < latestProducts.Count ? latestProducts[position] : null;
    }

    public static CatalogSearchPlan? VerifyIsolatedBound(string text, bool hasScreenSize)
    {
        var bound = IsolatedBound().Match(text);
        if (!bound.Success || !decimal.TryParse(bound.Groups["amount"].Value.Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        if (hasScreenSize && amount < 100 && !bound.Groups["currency"].Success)
        {
            return new CatalogSearchPlan("clarify_unit", null);
        }

        return new CatalogSearchPlan("refine", new Dictionary<string, object?>
        {
            [bound.Groups["upper"].Success ? "maxPrice" : "minPrice"] = amount,
        });
    }

    public void PreserveExplicitLaptopScreenSize(string text)
    {
        if (Filters is null || !Filters.TryGetValue("category", out var category) ||
            category is not JsonElement { ValueKind: JsonValueKind.String } categoryValue ||
            !string.Equals(categoryValue.GetString(), "Laptops", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var sizes = InchMeasurement().Matches(text);
        if (sizes.Count != 1 || ScreenRangePrefix().IsMatch(text[..sizes[0].Index]) ||
            !decimal.TryParse(sizes[0].Groups["amount"].Value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size) || size <= 0)
        {
            return;
        }

        object[] otherSpecs = [];
        if (Filters.TryGetValue("specFilters", out var value) && value is JsonElement { ValueKind: JsonValueKind.Array } specs)
        {
            otherSpecs = specs.EnumerateArray().Where(spec =>
                    spec.ValueKind != JsonValueKind.Object || !spec.TryGetProperty("name", out var name) ||
                    name.ValueKind != JsonValueKind.String || !string.Equals(name.GetString()?.Trim(), "Screen Size", StringComparison.OrdinalIgnoreCase))
                .Select(spec => (object)spec).ToArray();
        }

        object[] verifiedSpecs = [new { name = "Screen Size", min = size, max = size }, .. otherSpecs];
        Filters["specFilters"] = verifiedSpecs;
    }

    public void PreserveExplicitBudget(string text)
    {
        if (Filters is null || ReadBudgetSuffix(text) is not { } budget)
        {
            return;
        }

        Filters[budget.Upper ? "maxPrice" : "minPrice"] = budget.Amount;
        Filters[budget.Upper ? "minPrice" : "maxPrice"] = null;
    }

    internal static (bool Upper, decimal Amount, string Prefix)? ReadBudgetSuffix(string text, bool requirePriceContext = true)
    {
        var bound = BudgetSuffix().Match(text);
        if (!bound.Success ||
            !decimal.TryParse(bound.Groups["amount"].Value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
            amount > 99_999_999.99m)
        {
            return null;
        }

        var prefix = text[..bound.Index];
        if (OtherBudgetBound().IsMatch(prefix) || (requirePriceContext &&
            !(bound.Groups["currency"].Success || bound.Groups["dollar"].Success ||
                bound.Groups["price"].Success || ScreenBeforeBudget().IsMatch(prefix))))
        {
            return null;
        }

        var upper = bound.Groups["upper"].Success || bound.Groups["under"].Success;
        // Las comparaciones del catálogo incluyen el extremo y los precios tienen precisión de centavos.
        if (bound.Groups["under"].Success && amount > 0)
        {
            amount -= 0.01m;
        }
        else if (bound.Groups["over"].Success)
        {
            amount += 0.01m;
        }

        return (upper, amount, prefix.Trim());
    }

    public void DiscardDefaultPriceBounds(string text)
    {
        if (Filters is null || ExplicitZeroPrice().IsMatch(text))
        {
            return;
        }

        foreach (var key in new[] { "minPrice", "maxPrice" })
        {
            if (Filters.TryGetValue(key, out var value) && value is JsonElement { ValueKind: JsonValueKind.Number } number &&
                number.TryGetDecimal(out var price) && price == 0)
            {
                Filters.Remove(key);
            }
        }
    }

    // Un límite autocontenido no puede introducir una categoría ni reemplazar una especificación previa.
    [GeneratedRegex(@"^\s*(?:¿\s*)?(?:quiero\s+)?(?:por\s+)?(?:(?<upper>hasta|(?:menos|menores)\s+(?:de|a))|desde|(?:m[aá]s|mayores)\s+(?:de|a))\s+(?<amount>[0-9]+(?:[.,][0-9]{1,2})?)(?:\s+(?<currency>usd|d[oó]lares|(?:de\s+)?precio))?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IsolatedBound();

    [GeneratedRegex(@"\bMN-[A-Z0-9]+-[0-9]+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductIdPattern();

    [GeneratedRegex(@"\b(?:el|la|del)\s+(?<position>" + ComparisonMemory.Ordinal + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductPosition();

    [GeneratedRegex(@"\b(?<amount>[0-9]{1,2}(?:[.,][0-9]{1,2})?)\s+pulgadas?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InchMeasurement();

    [GeneratedRegex(@"\b(?:entre\s+[0-9.,]+\s+y|de\s+[0-9.,]+\s+a|(?:menos|m[aá]s|menor(?:es)?|mayor(?:es)?)\s+(?:de|a)|hasta|desde|m[ií]nimo|m[aá]ximo|aproximadamente)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenRangePrefix();

    [GeneratedRegex(@"\b(?<price>(?:de\s+)?precio\s+)?(?:(?<upper>no\s+(?:(?:valga|cueste)\s+)?m[aá]s\s+de|no\s+supere|hasta|como\s+m[aá]ximo|a\s+lo\s+sumo)|(?:no\s+(?:(?:valga|cueste)\s+)?menos\s+de|desde|a\s+partir\s+de|como\s+m[ií]nimo|al\s+menos)|(?<under>(?:menos|menor(?:es)?)\s+(?:de|a))|(?<over>(?:m[aá]s|mayor(?:es)?)\s+(?:de|a)))\s+(?<dollar>\$\s*)?(?<amount>[0-9]+(?:[.,][0-9]{1,2})?)(?:\s+(?<currency>usd|d[oó]lares))?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BudgetSuffix();

    [GeneratedRegex(@"\b(?:entre|hasta|desde|(?:menos|menor(?:es)?|m[aá]s|mayor(?:es)?)\s+(?:de|a))\s+\$?\s*[0-9]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherBudgetBound();

    [GeneratedRegex(@"[0-9]\s+pulgadas?\s*[,;]?\s*(?:que\s+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenBeforeBudget();

    [GeneratedRegex(@"\b(?:0|cero|gratis|gratuit[oa]s?|sin\s+costo)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitZeroPrice();
}
