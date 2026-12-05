using System.Globalization;

namespace MercaNova.Api.Assistant;

internal static class CartQuantity
{
    // Los números escritos con letras se acotan a las cantidades habituales del carrito.
    public const string NumberPattern = @"[0-9]+|un[oa]?|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce";

    public static int Read(string value) => value.ToLowerInvariant() switch
    {
        "un" or "uno" or "una" => 1,
        "dos" => 2,
        "tres" => 3,
        "cuatro" => 4,
        "cinco" => 5,
        "seis" => 6,
        "siete" => 7,
        "ocho" => 8,
        "nueve" => 9,
        "diez" => 10,
        "once" => 11,
        "doce" => 12,
        _ => int.TryParse(value, CultureInfo.InvariantCulture, out var count) ? count : -1,
    };
}
