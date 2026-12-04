using MercaNova.Api.Cart;
using MercaNova.Api.Common;
using MercaNova.Api.Persistence;

namespace MercaNova.Api.Checkout;

/// <summary>
/// Preview del checkout (RF-11, RF-12, D13): valida datos, carrito, precios y stock actuales y guarda
/// un resumen de un solo uso que vence a los 10 minutos. No modifica stock.
/// </summary>
public sealed class CheckoutService(
    MercaNovaDbContext db, CartReader cartReader, TimeProvider time, ILogger<CheckoutService> logger)
{
    public async Task<ServiceResult<CheckoutPreviewDto>> CreatePreviewAsync(
        Guid sessionId, CheckoutRequest? request, CancellationToken cancellationToken)
    {
        var (checkout, errors) = CheckoutRequestValidator.Validate(request);
        if (checkout is null)
        {
            return ServiceError.Validation(errors);
        }

        if (checkout.PickupWarehouseId is { } warehouseId)
        {
            var warehouse = await db.Warehouses.FindAsync([warehouseId], cancellationToken);
            if (warehouse is not { PickupEnabled: true })
            {
                return ServiceError.Validation(new Dictionary<string, string[]>
                {
                    ["fulfillment.pickupWarehouseId"] = ["La sucursal elegida no existe o no admite retiro."],
                });
            }
        }

        var cart = await cartReader.FindCartAsync(sessionId, cancellationToken);
        var lines = cart is null ? [] : await cartReader.LoadLinesAsync(cart.CartId, cancellationToken);
        if (lines.Count == 0)
        {
            return ServiceError.Conflict(ErrorCodes.CartEmpty, "El carrito está vacío", "Agregá productos al carrito antes de continuar.");
        }

        var lineDtos = lines
            .Select(l => CartReader.ToLineDto(l, checkout.Method, checkout.PickupWarehouseId))
            .ToList();
        var subtotal = lineDtos.Sum(l => l.LineTotal);
        const decimal shippingCost = 0m; // Envío y retiro sin costo (D13).
        var now = time.GetUtcNow().UtcDateTime;

        var preview = new CheckoutPreview
        {
            PreviewId = Guid.CreateVersion7(),
            SessionId = sessionId,
            CartId = cart!.CartId,
            CartHash = CartHash.Compute(lines.Select(l => (l.Product.ProductId, l.Quantity))),
            Lines = lines
                .Select(l => new PreviewLine { ProductId = l.Product.ProductId, Quantity = l.Quantity, UnitPrice = l.UnitPrice })
                .ToList(),
            Subtotal = subtotal,
            ShippingCost = shippingCost,
            Total = subtotal + shippingCost,
            Currency = CartDto.Usd,
            Customer = checkout.Customer,
            FulfillmentMethod = checkout.Method,
            ShippingAddress = checkout.ShippingAddress,
            PickupWarehouseId = checkout.PickupWarehouseId,
            CanConfirm = lineDtos.All(l => l.Issue is null),
            CreatedAt = now,
            ExpiresAt = now + CheckoutPreview.Lifetime,
        };
        db.CheckoutPreviews.Add(preview);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Checkout preview {PreviewId} created for session {SessionId}: {LineCount} lines, {Total} USD, {FulfillmentMethod}, CanConfirm={CanConfirm}",
            preview.PreviewId, sessionId, lines.Count, preview.Total, FulfillmentMethodNames.ToName(preview.FulfillmentMethod), preview.CanConfirm);

        return new CheckoutPreviewDto(
            preview.PreviewId,
            lineDtos,
            preview.Subtotal,
            preview.ShippingCost,
            preview.Total,
            preview.Currency,
            CustomerDto.From(preview.Customer),
            FulfillmentDto.From(preview.FulfillmentMethod, preview.ShippingAddress, preview.PickupWarehouseId),
            preview.CanConfirm,
            CheckoutPreviewDto.SimulatedPaymentNote,
            preview.ExpiresAt);
    }
}
