using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MercaNova.Api.Checkout;

/// <summary>
/// Huella del contenido del carrito (producto y cantidad), guardada en el preview para detectar
/// CART_CHANGED al confirmar (D13). No depende del orden de las líneas.
/// </summary>
public static class CartHash
{
    public static string Compute(IEnumerable<(string ProductId, int Quantity)> lines)
    {
        var canonical = string.Join(
            '\n',
            lines
                .OrderBy(l => l.ProductId, StringComparer.Ordinal)
                .Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.ProductId}:{l.Quantity}")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
