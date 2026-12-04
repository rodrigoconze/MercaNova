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
        var available = await GetAvailableAsync(productId!, cancellationToken);
        if (available is null)
        {
            return ProductNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: true, cancellationToken);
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
        if (item is null)
        {
            db.CartItems.Add(new CartItem { CartId = cart!.CartId, ProductId = productId!, Quantity = newQuantity, AddedAt = now });
        }
        else
        {
            item.Quantity = newQuantity;
        }

        cart!.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Cart item added: {ProductId} x{Quantity} (now {LineQuantity}) for session {SessionId}",
            productId, quantity, newQuantity, sessionId);
        return await reader.GetCartAsync(sessionId, cancellationToken);
    }

    /// <summary>Reemplaza la cantidad de una línea. Un producto inactivo no se puede modificar, solo quitar.</summary>
    public async Task<ServiceResult<CartDto>> UpdateItemAsync(
        Guid sessionId, string productId, UpdateCartItemRequest? request, CancellationToken cancellationToken)
    {
        if (QuantityError(request?.Quantity) is { } quantityError)
        {
            return ServiceError.Validation(new Dictionary<string, string[]> { ["quantity"] = [quantityError] });
        }

        var quantity = request!.Quantity!.Value;
        var available = await GetAvailableAsync(productId, cancellationToken);
        if (available is null)
        {
            return ProductNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        var item = cart is null
            ? null
            : await db.CartItems.SingleOrDefaultAsync(i => i.CartId == cart.CartId && i.ProductId == productId, cancellationToken);
        if (item is null)
        {
            return CartItemNotFound();
        }

        if (StockError(quantity, available.Value, current: null) is { } stockError)
        {
            return stockError;
        }

        item.Quantity = quantity;
        cart!.UpdatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Cart item updated: {ProductId} x{Quantity} for session {SessionId}", productId, quantity, sessionId);
        return await reader.GetCartAsync(sessionId, cancellationToken);
    }

    /// <summary>Quita una línea, también si el producto pasó a inactivo.</summary>
    public async Task<ServiceResult<CartDto>> RemoveItemAsync(Guid sessionId, string productId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        var removed = cart is null
            ? 0
            : await db.CartItems
                .Where(i => i.CartId == cart.CartId && i.ProductId == productId)
                .ExecuteDeleteAsync(cancellationToken);
        if (removed == 0)
        {
            return CartItemNotFound();
        }

        cart!.UpdatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Cart item removed: {ProductId} for session {SessionId}", productId, sessionId);
        return await reader.GetCartAsync(sessionId, cancellationToken);
    }

    public async Task<CartDto> ClearAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var cart = await LockCartAsync(sessionId, createIfMissing: false, cancellationToken);
        if (cart is not null)
        {
            var removed = await db.CartItems.Where(i => i.CartId == cart.CartId).ExecuteDeleteAsync(cancellationToken);
            cart.UpdatedAt = time.GetUtcNow().UtcDateTime;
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
