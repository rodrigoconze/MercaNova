using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Cart;

/// <summary>
/// Carrito de la sesión (RF-09, RF-10). Valida cantidades (1 a 10 por producto) y stock total actual.
/// Las modificaciones bloquean la fila del carrito, así que dos requests de la misma sesión no se pisan
/// y una orden en curso no se mezcla con un cambio del carrito.
/// </summary>
public sealed class CartService(MercaNovaDbContext db, CartReader reader, TimeProvider time, ILogger<CartService> logger)
{
    public Task<CartDto> GetCartAsync(Guid sessionId, CancellationToken cancellationToken) =>
        reader.GetCartAsync(sessionId, cancellationToken);

    /// <summary>Agrega un producto; si ya estaba, suma a la cantidad existente.</summary>
    public async Task<ServiceResult<CartDto>> AddItemAsync(
        Guid sessionId, AddCartItemRequest? request, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var productId = request?.ProductId?.Trim();
        if (string.IsNullOrEmpty(productId))
        {
            errors["productId"] = ["Indicá el producto."];
        }

        if (QuantityError(request?.Quantity) is { } quantityError)
        {
            errors["quantity"] = [quantityError];
        }

        if (errors.Count > 0)
        {
            return ServiceError.Validation(errors);
        }

        var quantity = request!.Quantity!.Value;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: true, cancellationToken);
        var available = await GetAvailableAsync(productId!, cancellationToken);
        if (available is null)
        {
            return ProductNotFound();
        }

        var item = await db.CartItems.SingleOrDefaultAsync(
            i => i.CartId == cart!.CartId && i.ProductId == productId, cancellationToken);
        var current = item?.Quantity ?? 0;
        var newQuantity = current + quantity;

        if (newQuantity > ShoppingCart.MaxQuantity)
        {
            return ServiceError.Validation(new Dictionary<string, string[]>
            {
                ["quantity"] = [$"Podés llevar hasta {ShoppingCart.MaxQuantity} unidades por producto y ya tenés {current} en el carrito."],
            });
        }

        if (StockError(newQuantity, available.Value, current) is { } stockError)
        {
            return stockError;
        }

        var now = time.GetUtcNow().UtcDateTime;
        ApplyQuantity(cart!, item, productId!, newQuantity, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Cart item added: {ProductId} x{Quantity} (now {LineQuantity}) for session {SessionId}",
            productId, quantity, newQuantity, sessionId);
        return await ReadChangedCartAsync(cart!, productId!, current, newQuantity, cancellationToken);
    }

    /// <summary>Reemplaza la cantidad de una línea. Un producto inactivo no se puede modificar, solo quitar.</summary>
    public Task<ServiceResult<CartDto>> UpdateItemAsync(
        Guid sessionId, string productId, UpdateCartItemRequest? request, CancellationToken cancellationToken) =>
        WriteQuantityAsync(sessionId, productId, request?.Quantity, QuantityChange.Replace, cancellationToken);

    internal Task<ServiceResult<CartDto>> SetQuantityAsync(
        Guid sessionId, string productId, int quantity, CancellationToken cancellationToken) =>
        WriteQuantityAsync(sessionId, productId, quantity, QuantityChange.Set, cancellationToken);

    internal Task<ServiceResult<CartDto>> DecreaseQuantityAsync(
        Guid sessionId, string productId, int quantity, CancellationToken cancellationToken) =>
        WriteQuantityAsync(sessionId, productId, quantity, QuantityChange.Decrease, cancellationToken);

    private enum QuantityChange { Replace, Set, Decrease }

    private async Task<ServiceResult<CartDto>> WriteQuantityAsync(
        Guid sessionId, string productId, int? quantity, QuantityChange change, CancellationToken cancellationToken)
    {
        if (QuantityError(quantity) is { } quantityError)
        {
            return ServiceError.Validation(new Dictionary<string, string[]> { ["quantity"] = [quantityError] });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: change == QuantityChange.Set, cancellationToken);
        var available = await GetAvailableAsync(productId, cancellationToken);
        if (available is null && change != QuantityChange.Decrease)
        {
            return ProductNotFound();
        }

        var item = cart is null
            ? null
            : await db.CartItems.SingleOrDefaultAsync(i => i.CartId == cart.CartId && i.ProductId == productId, cancellationToken);
        if (item is null && change != QuantityChange.Set)
        {
            return CartItemNotFound();
        }

        var requested = quantity!.Value;
        var updated = change == QuantityChange.Decrease ? item!.Quantity - requested : requested;
        if (updated < 0)
        {
            return ServiceError.Validation(new Dictionary<string, string[]>
            {
                ["quantity"] = [$"El carrito solo tiene {item!.Quantity} unidades de ese producto."],
            });
        }

        if (updated > 0 && available is null)
        {
            return ProductNotFound();
        }

        if (change != QuantityChange.Decrease && StockError(updated, available!.Value, current: null) is { } stockError)
        {
            return stockError;
        }

        var before = item?.Quantity ?? 0;
        ApplyQuantity(cart!, item, productId, updated, time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Cart item updated by {Change}: {ProductId} x{Quantity} for session {SessionId}", change, productId, updated, sessionId);
        return await ReadChangedCartAsync(cart!, productId, before, updated, cancellationToken);
    }

    private void ApplyQuantity(ShoppingCart cart, CartItem? item, string productId, int quantity, DateTime now)
    {
        if (item is null && quantity > 0)
        {
            db.CartItems.Add(new CartItem { CartId = cart.CartId, ProductId = productId, Quantity = quantity, AddedAt = now });
        }
        else if (item is not null && quantity == 0)
        {
            db.CartItems.Remove(item);
        }
        else if (item is not null)
        {
            item.Quantity = quantity;
        }
        cart.MarkChanged(now);
    }

    private async Task<CartDto> ReadChangedCartAsync(ShoppingCart cart, string productId, int before, int after,
        CancellationToken cancellationToken)
    {
        var change = new CartChange(cart.CartId, productId, before, after, cart.UpdatedAt);
        return (await reader.GetCartAsync(cart.SessionId, cancellationToken)) with { Change = change };
    }

    /// <summary>Quita una línea, también si el producto pasó a inactivo.</summary>
    public async Task<ServiceResult<CartDto>> RemoveItemAsync(Guid sessionId, string productId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        var item = cart is null
            ? null
            : await db.CartItems.SingleOrDefaultAsync(i => i.CartId == cart.CartId && i.ProductId == productId, cancellationToken);
        if (item is null)
        {
            return CartItemNotFound();
        }

        var before = item.Quantity;
        ApplyQuantity(cart!, item, productId, 0, time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Cart item removed: {ProductId} for session {SessionId}", productId, sessionId);
        return await ReadChangedCartAsync(cart!, productId, before, 0, cancellationToken);
    }

    internal async Task<ServiceResult<CartDto>> UndoAsync(Guid sessionId, CartChange change, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        var item = cart is not null && cart.CartId == change.CartId && cart.UpdatedAt == change.Revision
            ? await db.CartItems.SingleOrDefaultAsync(i => i.CartId == cart.CartId && i.ProductId == change.ProductId, cancellationToken)
            : null;
        if (cart is null || cart.CartId != change.CartId || cart.UpdatedAt != change.Revision ||
            (item?.Quantity ?? 0) != change.AfterQuantity)
        {
            return ServiceError.Conflict(ErrorCodes.CartChanged, "El carrito cambió",
                "El carrito cambió desde esa acción. Revisá el resumen antes de hacer otro cambio.");
        }

        if (change.BeforeQuantity > 0)
        {
            var available = await GetAvailableAsync(change.ProductId, cancellationToken);
            if (available is null)
            {
                return ProductNotFound();
            }
            if (change.BeforeQuantity > change.AfterQuantity &&
                StockError(change.BeforeQuantity, available.Value, current: null) is { } error)
            {
                return error;
            }
        }

        ApplyQuantity(cart, item, change.ProductId, change.BeforeQuantity, time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Cart change undone: {ProductId} x{Quantity} for session {SessionId}",
            change.ProductId, change.BeforeQuantity, sessionId);
        return await reader.GetCartAsync(sessionId, cancellationToken);
    }

    public async Task<CartDto> ClearAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        if (cart is not null)
        {
            var removed = await db.CartItems.Where(i => i.CartId == cart.CartId).ExecuteDeleteAsync(cancellationToken);
            cart.MarkChanged(time.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Cart cleared: {LineCount} lines for session {SessionId}", removed, sessionId);
        }

        await transaction.CommitAsync(cancellationToken);
        return CartDto.Empty;
    }

    /// <summary>
    /// Bloquea (FOR UPDATE) el carrito de la sesión dentro de la transacción actual. Con
    /// <paramref name="createIfMissing"/> lo crea antes; ON CONFLICT evita el error si dos requests
    /// de la misma sesión lo crean a la vez.
    /// </summary>
    internal async Task<ShoppingCart?> LockCartAsync(Guid sessionId, bool createIfMissing, CancellationToken cancellationToken)
    {
        if (createIfMissing)
        {
            var now = time.GetUtcNow().UtcDateTime;
            await db.Database.ExecuteSqlAsync(
                $"""
                 INSERT INTO carts (cart_id, session_id, created_at, updated_at)
                 VALUES ({Guid.CreateVersion7()}, {sessionId}, {now}, {now})
                 ON CONFLICT (session_id) DO NOTHING
                 """,
                cancellationToken);
        }

        return await db.Carts
            .FromSql($"SELECT * FROM carts WHERE session_id = {sessionId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Stock total del producto activo, o null si no existe o está inactivo (404, regla 5).</summary>
    private async Task<int?> GetAvailableAsync(string productId, CancellationToken cancellationToken)
    {
        var product = await db.Products
            .AsNoTracking()
            .Where(p => p.ProductId == productId)
            .Select(p => new { Available = p.Inventory.Sum(i => i.AvailableQty) })
            .SingleOrDefaultAsync(cancellationToken);
        return product?.Available;
    }

    private static string? QuantityError(int? quantity) =>
        quantity is >= ShoppingCart.MinQuantity and <= ShoppingCart.MaxQuantity
            ? null
            : $"La cantidad tiene que estar entre {ShoppingCart.MinQuantity} y {ShoppingCart.MaxQuantity}.";

    /// <param name="current">Unidades que ya había en el carrito, para explicarlo en el mensaje (solo al agregar).</param>
    private static ServiceError? StockError(int quantity, int available, int? current)
    {
        if (available <= 0)
        {
            return ServiceError.Conflict(ErrorCodes.OutOfStock, "Producto sin stock", "Este producto no tiene stock disponible en este momento.");
        }

        if (quantity <= available)
        {
            return null;
        }

        var detail = current is > 0
            ? $"Hay {available} unidades disponibles y ya tenés {current} en el carrito."
            : $"Hay {available} unidades disponibles.";
        return ServiceError.Conflict(ErrorCodes.InsufficientStock, "Stock insuficiente", detail);
    }

    private static ServiceError ProductNotFound() =>
        ServiceError.NotFound(ErrorCodes.ProductNotFound, "Producto no encontrado", "El producto no existe o ya no está a la venta.");

    private static ServiceError CartItemNotFound() =>
        ServiceError.NotFound(ErrorCodes.CartItemNotFound, "Producto no encontrado en el carrito", "Ese producto no está en tu carrito.");
}
