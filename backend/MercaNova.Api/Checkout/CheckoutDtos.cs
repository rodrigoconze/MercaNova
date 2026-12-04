using MercaNova.Api.Cart;

namespace MercaNova.Api.Checkout;

// Entrada: todo nullable para validar en el servicio y responder 422 con errores por campo.

public sealed record CustomerInput(string? FullName, string? Email, string? Phone);

public sealed record ShippingAddressInput(string? Street, string? City, string? Department, string? Notes);

public sealed record FulfillmentInput(string? Method, ShippingAddressInput? ShippingAddress, string? PickupWarehouseId);

/// <summary>Schema CheckoutRequest.</summary>
public sealed record CheckoutRequest(CustomerInput? Customer, FulfillmentInput? Fulfillment);

public sealed record CreateOrderRequest(Guid? PreviewId, bool? Confirm);

// Salida: forma exacta del contrato.

public sealed record CustomerDto(string FullName, string Email, string Phone)
{
    public static CustomerDto From(CustomerInfo c) => new(c.FullName, c.Email, c.Phone);
}

public sealed record ShippingAddressDto(string Street, string? City, string? Department, string? Notes)
{
    public static ShippingAddressDto? From(ShippingAddress? a) =>
        a is null ? null : new(a.Street, a.City, a.Department, a.Notes);
}

/// <summary>Schema Fulfillment: <see cref="Method"/> es SHIPPING o PICKUP.</summary>
public sealed record FulfillmentDto(string Method, ShippingAddressDto? ShippingAddress, string? PickupWarehouseId)
{
    public static FulfillmentDto From(FulfillmentMethod method, ShippingAddress? address, string? pickupWarehouseId) =>
        new(FulfillmentMethodNames.ToName(method), ShippingAddressDto.From(address), pickupWarehouseId);
}

/// <summary>Schema CheckoutPreview.</summary>
public sealed record CheckoutPreviewDto(
    Guid PreviewId,
    IReadOnlyList<CartLineDto> Lines,
    decimal Subtotal,
    decimal ShippingCost,
    decimal Total,
    string Currency,
    CustomerDto Customer,
    FulfillmentDto Fulfillment,
    bool CanConfirm,
    string PaymentNote,
    DateTime ExpiresAt)
{
    public const string SimulatedPaymentNote = "Pago simulado. No se solicitan datos de tarjeta.";
}

/// <summary>Schema OrderSummary.</summary>
public sealed record OrderSummaryDto(
    string OrderNumber,
    DateTime CreatedAt,
    string Status,
    decimal Total,
    int ItemCount,
    string FulfillmentMethod);

public sealed record OrderAllocationDto(string WarehouseId, string WarehouseName, int Quantity);

public sealed record OrderItemDto(
    string ProductId,
    string Sku,
    string ProductName,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal,
    IReadOnlyList<OrderAllocationDto> Allocations);

/// <summary>Schema Order (OrderSummary + detalle).</summary>
public sealed record OrderDto(
    string OrderNumber,
    DateTime CreatedAt,
    string Status,
    decimal Total,
    int ItemCount,
    string FulfillmentMethod,
    CustomerDto Customer,
    FulfillmentDto Fulfillment,
    decimal Subtotal,
    decimal ShippingCost,
    string Currency,
    IReadOnlyList<OrderItemDto> Items)
{
    /// <summary>Requiere Items → Allocations → Warehouse cargados.</summary>
    public static OrderDto From(Order o) => new(
        o.OrderNumber,
        o.CreatedAt,
        o.Status,
        o.Total,
        o.Items.Sum(i => i.Quantity),
        FulfillmentMethodNames.ToName(o.FulfillmentMethod),
        new CustomerDto(o.CustomerName, o.CustomerEmail, o.CustomerPhone),
        FulfillmentDto.From(o.FulfillmentMethod, o.ShippingAddress, o.PickupWarehouseId),
        o.Subtotal,
        o.ShippingCost,
        o.Currency,
        o.Items
            .OrderBy(i => i.ProductId, StringComparer.Ordinal)
            .Select(i => new OrderItemDto(
                i.ProductId,
                i.Sku,
                i.ProductName,
                i.UnitPrice,
                i.Quantity,
                i.LineTotal,
                i.Allocations
                    .OrderBy(a => a.WarehouseId, StringComparer.Ordinal)
                    .Select(a => new OrderAllocationDto(a.WarehouseId, a.Warehouse.Name, a.Quantity))
                    .ToList()))
            .ToList());
}
