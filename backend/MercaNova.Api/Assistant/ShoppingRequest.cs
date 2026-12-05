using System.Text.RegularExpressions;

namespace MercaNova.Api.Assistant;

internal static partial class ShoppingRequest
{
    public const string HelpMessage = """
        Puedo ayudarte con estas acciones:
        • Buscar y recomendar productos por presupuesto, marca o características. Ejemplo: «Buscá laptops de 14 pulgadas hasta 1200 dólares».
        • Comparar opciones y consultar precio, stock o especificaciones. Ejemplo: «Compará las dos primeras» o «¿Qué stock tiene MN-LAP-0021?».
        • Agregar o quitar productos, sumar o restar unidades y fijar el total de una línea. Ejemplo: «Quiero tres unidades de ese modelo».
        • Deshacer el último cambio que hice en tu carrito. Decime «Deshacé el último cambio».
        • Revisar si podés continuar al checkout. Decime «Quiero continuar con la compra» para obtener el enlace.

        En el checkout revisás y confirmás la compra. En «Mis órdenes» podés ver tus compras. Con «Nuevo chat» podés empezar otra conversación.
        """;

    public static bool IsHelp(string text) => HelpQuestion().IsMatch(text);
    public static bool WantsCategories(string text) => CategoryQuestion().IsMatch(text);

    [GeneratedRegex(@"^\s*¿?\s*(?:(?:qu[eé]|cu[aá]les)\s+(?:son\s+)?(?:las\s+)?(?:categor[ií]as(?:\s+de\s+productos)?|tipos\s+de\s+productos)\s*(?:hay|tienen|ten[eé]s|venden|vend[eé]s|ofrecen|ofrec[eé]s|est[aá]n\s+disponibles)?|(?:list[aá]me|list[aá]|mostr[aá]me|mu[eé]strame|decime|dime|quiero\s+ver)\s+(?:las\s+)?categor[ií]as(?:\s+de\s+productos)?|categor[ií]as(?:\s+de\s+productos)?)(?:\s+(?:del\s+cat[aá]logo|en\s+(?:el\s+cat[aá]logo|mercanova)))?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CategoryQuestion();

    public static string? PurchaseName(string text)
    {
        var match = PurchaseByName().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var name = ProductName(match.Groups["name"].Value);
        return name.Length is >= 3 and <= 120 ? name : null;
    }

    public static string ProductName(string text) => ProductPrefix().Replace(text.Trim(), "").Trim();

    public static bool WantsCheckout(string text) => CheckoutRequest().IsMatch(text);
    public static bool WantsCartSummary(string text) => CartSummary().IsMatch(text);

    public static string? RecommendationClause(string text)
    {
        var match = Recommendation().Match(text);
        return match.Success ? match.Groups["query"].Value.Trim() : null;
    }

    [GeneratedRegex(@"(?:[,;.]\s*|\s+y\s+)(?:por\s+favor\s+)?(?:recomend[aá]me|recomi[eé]ndame|suger[ií]me|sugi[eé]reme|mostr[aá]me|mu[eé]strame|busc[aá]me|dame\s+opciones\s+de)\s+(?<query>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Recommendation();

    [GeneratedRegex(@"^\s*¿?\s*(?:ayuda|(?:dime|decime|mostrame|mu[eé]strame)\s+(?:todo\s+lo\s+que\s+)?(?:qu[eé]\s+)?(?:(?:acciones|cosas)\s+)?(?:pod[eé]s|puedes|puedo)\s+hacer|qu[eé]\s+(?:(?:acciones|cosas|operaciones|funciones)\s+)?(?:pod[eé]s|puedes|puedo)\s+hacer|(?:en\s+)?qu[eé]\s+me\s+(?:pod[eé]s|puedes)\s+ayudar|(?:cu[aá]les\s+son\s+)?tus\s+(?:funciones|capacidades))(?:\s+(?:ac[aá]|aqu[ií]|en\s+(?:esta\s+app|este\s+chat|mercanova)|con\s+(?:este\s+chat|el\s+asistente)))?[.?!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HelpQuestion();

    [GeneratedRegex(@"^\s*(?:quiero|me\s+gustar[ií]a|quisiera)\s+(?:comprar|(?:hacer|realizar)\s+(?:una|la)\s+compra\s+(?:del?|de\s+la))\s+(?<name>[^\r\n?!]+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PurchaseByName();

    [GeneratedRegex(@"^(?:(?:un|una|el|la)\s+)?(?:(?:teclado|laptop|notebook|auriculares?|monitor|producto|modelo)\s+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductPrefix();

    [GeneratedRegex(@"^\s*(?:ahora\s+)?(?:(?:quiero|necesito)\s+)?(?:(?:seguir|continuar|proceder)\s+con|finalizar|confirmar|realizar|hacer)\s+(?:la|mi)\s+compra[.!?\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CheckoutRequest();

    [GeneratedRegex(@"^\s*¿?\s*(?:qu[eé]\s+(?:tengo|hay)\s+en\s+(?:mi|el)\s+carrito|(?:mostr[aá]me|mu[eé]strame|quiero\s+ver)\s+(?:mi|el)\s+carrito|cu[aá]l\s+es\s+(?:mi|el)\s+subtotal)[.!?\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CartSummary();
}
