using System.Diagnostics;
using System.Globalization;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MercaNova.Api.Checkout;

/// <summary>Orden creada, o la misma orden si se repitió la Idempotency-Key.</summary>
public sealed record OrderCreation(OrderDto Order, bool Replayed);

/// <summary>
/// Confirmación de la compra (RF-12 a RF-16, D13). La orden solo se crea a partir de un preview vigente,
/// sin usar y de la misma sesión (regla 3), y la orden y el descuento de stock van en una única
/// transacción que bloquea las filas de inventario en orden (product_id, warehouse_id) (regla 2).
/// </summary>
public sealed class OrderService(
    MercaNovaDbContext db, CartService carts, TimeProvider time, ILogger<OrderService> logger)
{
    private const string IdempotencyKeyIndex = "ix_orders_idempotency_key";

    public async Task<ServiceResult<OrderCreation>> CreateOrderAsync(
        Guid sessionId, Guid idempotencyKey, Guid previewId, CancellationToken cancellationToken)
    {
        // Reintento de un request que ya creó la orden: misma respuesta, sin volver a validar.
        if (await FindByIdempotencyKeyAsync(sessionId, idempotencyKey, cancellationToken) is { } existing)
        {
            return existing;
        }

        var started = Stopwatch.GetTimestamp();
        var result = await TryCreateAsync(sessionId, idempotencyKey, previewId, cancellationToken);

        if (result.Error is { } error)
        {
            logger.LogWarning(
                "Order rejected with {Code} for preview {PreviewId}, session {SessionId}",
                error.Code, previewId, sessionId);
        }
        else if (!result.Value!.Replayed)
        {
            var order = result.Value.Order;
            logger.LogInformation(
                "Order {OrderNumber} created for session {SessionId}: {ItemCount} items, {Total} USD, {FulfillmentMethod} in {ElapsedMs} ms",
                order.OrderNumber, sessionId, order.ItemCount, order.Total, order.FulfillmentMethod,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        return result;
    }

    public async Task<IReadOnlyList<OrderSummaryDto>> GetOrdersAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var orders = await db.Orders
            .AsNoTracking()
            .Where(o => o.SessionId == sessionId)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new
            {
                o.OrderNumber,
                o.CreatedAt,
                o.Status,
                o.Total,
                ItemCount = o.Items.Sum(i => i.Quantity),
                o.FulfillmentMethod,
            })
            .ToListAsync(cancellationToken);

        return orders
            .Select(o => new OrderSummaryDto(
                o.OrderNumber, o.CreatedAt, o.Status, o.Total, o.ItemCount, FulfillmentMethodNames.ToName(o.FulfillmentMethod)))
            .ToList();
    }

    /// <summary>Detalle de una orden de la sesión. La orden de otra sesión responde 404, como si no existiera.</summary>
    public async Task<ServiceResult<OrderDto>> GetOrderAsync(Guid sessionId, string orderNumber, CancellationToken cancellationToken)
    {
        var order = await LoadOrders()
            .SingleOrDefaultAsync(o => o.OrderNumber == orderNumber && o.SessionId == sessionId, cancellationToken);
        return order is null
            ? ServiceError.NotFound(ErrorCodes.OrderNotFound, "Orden no encontrada", $"No encontramos la orden {orderNumber}.")
            : OrderDto.From(order);
    }

    private async Task<ServiceResult<OrderCreation>> TryCreateAsync(
        Guid sessionId, Guid idempotencyKey, Guid previewId, CancellationToken cancellationToken)
    {
        try
        {
            return await CreateInTransactionAsync(sessionId, idempotencyKey, previewId, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation,
                                               ConstraintName: IdempotencyKeyIndex,
                                           })
        {
            // Dos requests simultáneos con la misma key y previews distintos: ganó el otro.
            db.ChangeTracker.Clear();
            return await FindByIdempotencyKeyAsync(sessionId, idempotencyKey, cancellationToken) is { } existing
                ? existing
                : IdempotencyKeyInUse();
        }
    }

    private async Task<ServiceResult<OrderCreation>> CreateInTransactionAsync(
        Guid sessionId, Guid idempotencyKey, Guid previewId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;

        // 1. Preview bloqueado: dos confirmaciones del mismo preview se serializan acá y la segunda
        //    lo encuentra usado (o encuentra la orden de su misma Idempotency-Key).
        var preview = await db.CheckoutPreviews
            .FromSql($"SELECT * FROM checkout_previews WHERE preview_id = {previewId} AND session_id = {sessionId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (preview is null)
        {
            return ServiceError.NotFound(ErrorCodes.PreviewNotFound, "Resumen no encontrado", "Volvé al checkout para generar un nuevo resumen.");
        }

        if (await FindByIdempotencyKeyAsync(sessionId, idempotencyKey, cancellationToken) is { } existing)
        {
            return existing;
        }

        if (preview.UsedAt is not null)
        {
            return ServiceError.Conflict(ErrorCodes.PreviewUsed, "Este resumen ya se usó", "Ya se registró una compra con este resumen. Revisá tus órdenes.");
        }

        if (now >= preview.ExpiresAt)
        {
            return ServiceError.Conflict(ErrorCodes.PreviewExpired, "El resumen venció", "Pasaron más de 10 minutos. Revisá el resumen otra vez antes de confirmar.");
        }

        if (!preview.CanConfirm)
        {
            return ServiceError.Conflict(ErrorCodes.PreviewNotConfirmable, "El resumen no se puede confirmar", "Hay productos con problemas de stock. Corregí el carrito y generá un nuevo resumen.");
        }

        // 2. Carrito bloqueado (mismo orden de bloqueo que las operaciones del carrito: carrito → inventario).
        var cart = await carts.LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        var cartLines = cart is null
            ? []
            : await db.CartItems
                .AsNoTracking()
                .Where(i => i.CartId == cart.CartId)
                .Select(i => new { i.ProductId, i.Quantity })
                .ToListAsync(cancellationToken);
        if (cart?.CartId != preview.CartId
            || CartHash.Compute(cartLines.Select(l => (l.ProductId, l.Quantity))) != preview.CartHash)
        {
            return ServiceError.Conflict(ErrorCodes.CartChanged, "El carrito cambió", "El carrito cambió después del resumen. Revisalo y confirmá otra vez.");
        }

        // 3. Productos y precios actuales (regla 1).
        var productIds = preview.Lines.Select(l => l.ProductId).ToList();
        var products = await db.Products
            .IgnoreQueryFilters([QueryFilters.ActiveProducts])
            .AsNoTracking()
            .Include(p => p.Price)
            .Where(p => productIds.Contains(p.ProductId))
            .ToDictionaryAsync(p => p.ProductId, cancellationToken);

        if (preview.Lines.FirstOrDefault(l => !products[l.ProductId].Active) is { } inactive)
        {
            return ServiceError.Conflict(ErrorCodes.ProductInactive, "Producto no disponible", $"{products[inactive.ProductId].Name} ya no está a la venta. Quitalo del carrito para continuar.");
        }

        if (preview.Lines.FirstOrDefault(l => products[l.ProductId].Price!.CurrentPrice != l.UnitPrice) is { } repriced)
        {
            var product = products[repriced.ProductId];
            return ServiceError.Conflict(ErrorCodes.PriceChanged, "El precio cambió", string.Create(CultureInfo.InvariantCulture, $"El precio de {product.Name} cambió de {repriced.UnitPrice:0.00} a {product.Price!.CurrentPrice:0.00} USD. Revisá el resumen y confirmá otra vez."));
        }

        // 4. Inventario bloqueado en orden determinístico, para que dos compras no se crucen (deadlock).
        var productIdArray = productIds.ToArray();
        var inventory = await db.Inventory
            .FromSql($"SELECT * FROM inventory WHERE product_id = ANY({productIdArray}) ORDER BY product_id, warehouse_id FOR UPDATE")
            .ToListAsync(cancellationToken);
        var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.WarehouseId, cancellationToken);

        // 5. Asignación de depósitos y descuento de stock.
        var order = new Order
        {
            OrderId = Guid.CreateVersion7(),
            OrderNumber = await OrderNumbers.NextAsync(db, cancellationToken),
            SessionId = sessionId,
            PreviewId = preview.PreviewId,
            IdempotencyKey = idempotencyKey,
            Status = Order.StatusConfirmed,
            CustomerName = preview.Customer.FullName,
            CustomerEmail = preview.Customer.Email,
            CustomerPhone = preview.Customer.Phone,
            FulfillmentMethod = preview.FulfillmentMethod,
            ShippingAddress = preview.ShippingAddress is { } a
                ? new ShippingAddress { Street = a.Street, City = a.City, Department = a.Department, Notes = a.Notes }
                : null,
            PickupWarehouseId = preview.PickupWarehouseId,
            Subtotal = preview.Subtotal,
            ShippingCost = preview.ShippingCost,
            Total = preview.Total,
            Currency = preview.Currency,
            CreatedAt = now,
        };

        foreach (var line in preview.Lines)
        {
            var rows = inventory.Where(i => i.ProductId == line.ProductId).ToList();
            var stocks = rows
                .Select(i => new WarehouseStock(i.WarehouseId, i.AvailableQty, warehouses[i.WarehouseId].ShippingEnabled, warehouses[i.WarehouseId].PickupEnabled))
                .ToList();
            var allocations = preview.FulfillmentMethod == FulfillmentMethod.Pickup
                ? StockRules.AllocatePickup(line.Quantity, preview.PickupWarehouseId, stocks)
                : StockRules.AllocateShipping(line.Quantity, stocks);
            var product = products[line.ProductId];

            if (allocations is null)
            {
                return preview.FulfillmentMethod == FulfillmentMethod.Pickup
                    ? ServiceError.Conflict(ErrorCodes.InsufficientStockAtWarehouse, "Stock insuficiente en la sucursal", $"La sucursal elegida ya no tiene {line.Quantity} unidades de {product.Name}. Revisá el resumen.")
                    : ServiceError.Conflict(ErrorCodes.InsufficientStock, "Stock insuficiente", $"Ya no hay {line.Quantity} unidades disponibles de {product.Name}. Revisá el resumen.");
            }

            var item = new OrderItem
            {
                OrderItemId = Guid.CreateVersion7(),
                OrderId = order.OrderId,
                ProductId = line.ProductId,
                Sku = product.Sku,
                ProductName = product.Name,
                UnitPrice = line.UnitPrice,
                Quantity = line.Quantity,
                LineTotal = line.UnitPrice * line.Quantity,
            };

            foreach (var allocation in allocations)
            {
                var row = rows.Single(i => i.WarehouseId == allocation.WarehouseId);
                // Se descuenta lo físico y lo vendible; reserved queda igual (la base exige available = on_hand − reserved).
                row.OnHandQty -= allocation.Quantity;
                row.AvailableQty -= allocation.Quantity;
                row.Status = InventoryStatus.FromAvailable(row.AvailableQty);
                row.UpdatedAt = now;
                item.Allocations.Add(new OrderAllocation
                {
                    OrderItemId = item.OrderItemId,
                    WarehouseId = allocation.WarehouseId,
                    Quantity = allocation.Quantity,
                });
            }

            order.Items.Add(item);
        }

        // 6. Orden, preview usado y carrito vacío, todo en la misma transacción.
        db.Orders.Add(order);
        preview.UsedAt = now;
        cart!.MarkChanged(now);
        await db.SaveChangesAsync(cancellationToken);
        await db.CartItems.Where(i => i.CartId == cart.CartId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        var created = await LoadOrders().SingleAsync(o => o.OrderId == order.OrderId, cancellationToken);
        return new OrderCreation(OrderDto.From(created), Replayed: false);
    }

    /// <summary>
    /// Orden ya creada con esta key. Si la key la usó otra sesión, el request se rechaza: una key
    /// identifica un único intento de compra.
    /// </summary>
    private async Task<ServiceResult<OrderCreation>?> FindByIdempotencyKeyAsync(
        Guid sessionId, Guid idempotencyKey, CancellationToken cancellationToken)
    {
        var order = await LoadOrders().SingleOrDefaultAsync(o => o.IdempotencyKey == idempotencyKey, cancellationToken);
        if (order is null)
        {
            return null;
        }

        if (order.SessionId != sessionId)
        {
            return IdempotencyKeyInUse();
        }

        logger.LogInformation(
            "Idempotency-Key {IdempotencyKey} repeated: returning order {OrderNumber}", idempotencyKey, order.OrderNumber);
        return new OrderCreation(OrderDto.From(order), Replayed: true);
    }

    private IQueryable<Order> LoadOrders() =>
        db.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .ThenInclude(i => i.Allocations)
            .ThenInclude(a => a.Warehouse)
            .AsSplitQuery();

    private static ServiceError IdempotencyKeyInUse() =>
        ServiceError.Validation(
            new Dictionary<string, string[]> { [OrderHeaders.IdempotencyKey] = ["Esta Idempotency-Key ya se usó en otra compra."] });
}

public static class OrderHeaders
{
    public const string IdempotencyKey = "Idempotency-Key";
}
