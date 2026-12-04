using MercaNova.Api.Common;

namespace MercaNova.Api.Checkout;

/// <summary>Stock vendible de un producto en un depósito, con lo que el depósito admite.</summary>
public sealed record WarehouseStock(string WarehouseId, int AvailableQty, bool ShippingEnabled, bool PickupEnabled);

/// <summary>Unidades de una línea que salen de un depósito (RF-15).</summary>
public sealed record Allocation(string WarehouseId, int Quantity);

/// <summary>Problema de una línea que impide confirmar. Los valores son el enum <c>CartLine.issue</c> del contrato.</summary>
public static class LineIssues
{
    public const string ProductInactive = ErrorCodes.ProductInactive;
    public const string OutOfStock = ErrorCodes.OutOfStock;
    public const string InsufficientStock = ErrorCodes.InsufficientStock;
    public const string InsufficientStockAtWarehouse = ErrorCodes.InsufficientStockAtWarehouse;
}

/// <summary>
/// Reglas de stock del carrito, el preview y la orden (D13). Son funciones puras: el llamador les pasa
/// el stock leído de la base en el momento (en la orden, con las filas ya bloqueadas).
/// </summary>
public static class StockRules
{
    /// <summary>
    /// Problema de una línea, o null si se puede vender. Sin <paramref name="method"/> (carrito) se
    /// evalúa contra el stock total entre depósitos, que es lo que se le muestra al usuario.
    /// </summary>
    public static string? FindIssue(
        bool productActive,
        int quantity,
        IReadOnlyCollection<WarehouseStock> stocks,
        FulfillmentMethod? method = null,
        string? pickupWarehouseId = null)
    {
        if (!productActive)
        {
            return LineIssues.ProductInactive;
        }

        var eligible = method switch
        {
            FulfillmentMethod.Shipping => stocks.Where(s => s.ShippingEnabled),
            FulfillmentMethod.Pickup => stocks.Where(s => s.PickupEnabled),
            _ => stocks,
        };
        var total = eligible.Sum(s => Math.Max(s.AvailableQty, 0));
        if (total == 0)
        {
            return LineIssues.OutOfStock;
        }

        if (quantity > total)
        {
            return LineIssues.InsufficientStock;
        }

        return method switch
        {
            FulfillmentMethod.Shipping when AllocateShipping(quantity, stocks) is null => LineIssues.InsufficientStock,
            FulfillmentMethod.Pickup when AllocatePickup(quantity, pickupWarehouseId, stocks) is null =>
                LineIssues.InsufficientStockAtWarehouse,
            _ => null,
        };
    }

    /// <summary>
    /// Envío: un único depósito que cubra la cantidad (el de más stock); si ninguno alcanza, se reparte
    /// de mayor a menor disponibilidad. Empates por warehouse_id, para que sea determinístico.
    /// Null si el stock total no alcanza.
    /// </summary>
    public static IReadOnlyList<Allocation>? AllocateShipping(int quantity, IEnumerable<WarehouseStock> stocks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);
        var candidates = stocks
            .Where(s => s.ShippingEnabled && s.AvailableQty > 0)
            .OrderByDescending(s => s.AvailableQty)
            .ThenBy(s => s.WarehouseId, StringComparer.Ordinal)
            .ToList();

        if (candidates.Sum(s => s.AvailableQty) < quantity)
        {
            return null;
        }

        var allocations = new List<Allocation>();
        var remaining = quantity;
        foreach (var stock in candidates)
        {
            var take = Math.Min(stock.AvailableQty, remaining);
            allocations.Add(new Allocation(stock.WarehouseId, take));
            remaining -= take;
            if (remaining == 0)
            {
                break;
            }
        }

        return allocations;
    }

    /// <summary>Retiro: todo sale de la sucursal elegida. Null si no alcanza o si no admite retiro.</summary>
    public static IReadOnlyList<Allocation>? AllocatePickup(int quantity, string? warehouseId, IEnumerable<WarehouseStock> stocks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);
        var stock = stocks.FirstOrDefault(s => s.WarehouseId == warehouseId);
        return stock is { PickupEnabled: true } && stock.AvailableQty >= quantity
            ? [new Allocation(stock.WarehouseId, quantity)]
            : null;
    }

    /// <summary>Sucursales con retiro que cubren la cantidad completa de la línea (para sugerir en el preview).</summary>
    public static IReadOnlyList<string> PickupAlternatives(int quantity, IEnumerable<WarehouseStock> stocks) =>
        stocks
            .Where(s => s.PickupEnabled && s.AvailableQty >= quantity)
            .OrderBy(s => s.WarehouseId, StringComparer.Ordinal)
            .Select(s => s.WarehouseId)
            .ToList();
}
