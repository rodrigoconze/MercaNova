using MercaNova.Api.Catalog;
using MercaNova.Api.Checkout;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Cart;

/// <summary>Línea del carrito con el producto y su stock actuales (el producto puede estar inactivo).</summary>
public sealed record CartLineView(Product Product, int Quantity)
{
    public IReadOnlyList<WarehouseStock> Stocks { get; } = Product.Inventory
        .Select(i => new WarehouseStock(i.WarehouseId, i.AvailableQty, i.Warehouse.ShippingEnabled, i.Warehouse.PickupEnabled))
        .ToList();

    public decimal UnitPrice => Product.Price!.CurrentPrice;
}

/// <summary>Lee el carrito con precios y stock del momento. Lo comparten el carrito y el preview.</summary>
public sealed class CartReader(MercaNovaDbContext db)
{
    public async Task<ShoppingCart?> FindCartAsync(Guid sessionId, CancellationToken cancellationToken) =>
        await db.Carts.AsNoTracking().SingleOrDefaultAsync(c => c.SessionId == sessionId, cancellationToken);

    /// <summary>
    /// Líneas en el orden en que se agregaron. Incluye productos que pasaron a inactivos (ignorando el
    /// filtro) para poder marcarlos con PRODUCT_INACTIVE en lugar de hacerlos desaparecer sin aviso.
    /// </summary>
    public async Task<IReadOnlyList<CartLineView>> LoadLinesAsync(Guid cartId, CancellationToken cancellationToken)
    {
        var items = await db.CartItems
            .AsNoTracking()
            .Where(i => i.CartId == cartId)
            .OrderBy(i => i.AddedAt)
            .ThenBy(i => i.ProductId)
            .Select(i => new { i.ProductId, i.Quantity })
            .ToListAsync(cancellationToken);
        if (items.Count == 0)
        {
            return [];
        }

        var ids = items.Select(i => i.ProductId).ToList();
        var products = await db.Products
            .IgnoreQueryFilters([QueryFilters.ActiveProducts])
            .AsNoTracking()
            .WithSummaryData()
            .Where(p => ids.Contains(p.ProductId))
            .ToDictionaryAsync(p => p.ProductId, cancellationToken);

        return items.Select(i => new CartLineView(products[i.ProductId], i.Quantity)).ToList();
    }

    public async Task<CartDto> GetCartAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var cart = await FindCartAsync(sessionId, cancellationToken);
        if (cart is null)
        {
            return CartDto.Empty;
        }

        var lines = await LoadLinesAsync(cart.CartId, cancellationToken);
        return CartDto.From(lines.Select(l => ToLineDto(l)).ToList());
    }

    /// <summary>
    /// Arma la línea del contrato. Sin <paramref name="method"/> evalúa el stock total (carrito); con
    /// método, la asignación por depósito del preview, y en retiro sugiere sucursales alternativas.
    /// </summary>
    public static CartLineDto ToLineDto(CartLineView line, FulfillmentMethod? method = null, string? pickupWarehouseId = null)
    {
        var issue = StockRules.FindIssue(line.Product.Active, line.Quantity, line.Stocks, method, pickupWarehouseId);
        IReadOnlyList<WarehouseDto> alternatives = issue == LineIssues.InsufficientStockAtWarehouse
            ? StockRules.PickupAlternatives(line.Quantity, line.Stocks)
                .Select(id => WarehouseDto.From(line.Product.Inventory.First(i => i.WarehouseId == id).Warehouse))
                .ToList()
            : [];

        return new CartLineDto(
            ProductSummaryDto.From(line.Product),
            line.Quantity,
            line.UnitPrice,
            line.UnitPrice * line.Quantity,
            issue,
            alternatives);
    }
}
