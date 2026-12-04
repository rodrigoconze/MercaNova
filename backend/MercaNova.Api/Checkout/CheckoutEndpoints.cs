using MercaNova.Api.Common;

namespace MercaNova.Api.Checkout;

public static class CheckoutEndpoints
{
    /// <param name="api">Grupo /api con la sesión ya exigida (ver Program.cs).</param>
    public static RouteGroupBuilder MapCheckoutEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/checkout/preview", async (
                    Session session, CheckoutRequest? request, CheckoutService service, CancellationToken cancellationToken) =>
                (await service.CreatePreviewAsync(session.Id, request, cancellationToken)).ToResult(Results.Ok))
            .WithName("CreateCheckoutPreview")
            .WithTags("Checkout");

        var orders = api.MapGroup("/orders").WithTags("Orders");

        orders.MapPost("", CreateOrderAsync).WithName("CreateOrder");

        orders.MapGet("", async (Session session, OrderService service, CancellationToken cancellationToken) =>
                Results.Ok(await service.GetOrdersAsync(session.Id, cancellationToken)))
            .WithName("GetOrders");

        orders.MapGet("/{orderNumber}", async (
                    Session session, string orderNumber, OrderService service, CancellationToken cancellationToken) =>
                (await service.GetOrderAsync(session.Id, orderNumber, cancellationToken)).ToResult(Results.Ok))
            .WithName("GetOrder");

        return api;
    }

    /// <summary>
    /// Validación de forma: Idempotency-Key (UUID), confirmación explícita y previewId. Las reglas del
    /// preview, el carrito y el stock las aplica <see cref="OrderService"/>.
    /// </summary>
    private static async Task<IResult> CreateOrderAsync(
        Session session, HttpRequest http, CreateOrderRequest? request, OrderService service, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(http.Headers[OrderHeaders.IdempotencyKey], out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            return ServiceError.Validation(
                new Dictionary<string, string[]>
                {
                    [OrderHeaders.IdempotencyKey] = ["El header Idempotency-Key es obligatorio y debe ser un UUID."],
                },
                StatusCodes.Status400BadRequest).ToResult();
        }

        // Regla 3: sin confirm: true no hay orden, sin importar lo que traiga el resto del request.
        if (request?.Confirm is not true)
        {
            return new ServiceError(
                StatusCodes.Status400BadRequest,
                ErrorCodes.ConfirmationRequired,
                "Falta la confirmación",
                "Para registrar la compra tenés que confirmarla explícitamente.").ToResult();
        }

        if (request.PreviewId is not { } previewId || previewId == Guid.Empty)
        {
            return ServiceError.Validation(new Dictionary<string, string[]> { ["previewId"] = ["Falta el resumen a confirmar (previewId)."] }).ToResult();
        }

        var result = await service.CreateOrderAsync(session.Id, idempotencyKey, previewId, cancellationToken);
        return result.ToResult(created => Results.Created($"/api/orders/{created.Order.OrderNumber}", created.Order));
    }
}
