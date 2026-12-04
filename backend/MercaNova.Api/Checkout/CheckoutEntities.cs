using System.Globalization;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MercaNova.Api.Checkout;

// Preview y órdenes (D13). La confirmación se exige en el backend: una orden solo se crea con un
// previewId vigente, sin usar, de la misma sesión y confirm: true (regla 3).

public enum FulfillmentMethod
{
    Shipping,
    Pickup,
}

/// <summary>Valores del contrato (SHIPPING / PICKUP); también es lo que se guarda en la base.</summary>
public static class FulfillmentMethodNames
{
    public const string Shipping = "SHIPPING";
    public const string Pickup = "PICKUP";

    public static string ToName(FulfillmentMethod method) => method switch
    {
        FulfillmentMethod.Shipping => Shipping,
        FulfillmentMethod.Pickup => Pickup,
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null),
    };

    public static FulfillmentMethod Parse(string name) => name switch
    {
        Shipping => FulfillmentMethod.Shipping,
        Pickup => FulfillmentMethod.Pickup,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };
}

public sealed class CustomerInfo
{
    public required string FullName { get; set; }
    public required string Email { get; set; }
    public required string Phone { get; set; }
}

public sealed class ShippingAddress
{
    public required string Street { get; set; }
    public string? City { get; set; }
    public string? Department { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Línea congelada en el preview, para detectar CART_CHANGED / PRICE_CHANGED al confirmar.</summary>
public sealed class PreviewLine
{
    public required string ProductId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed class CheckoutPreview
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public Guid PreviewId { get; set; }
    public Guid SessionId { get; set; }
    public Guid CartId { get; set; }

    /// <summary>Hash de (product_id, quantity) del carrito al generar el preview.</summary>
    public required string CartHash { get; set; }

    public List<PreviewLine> Lines { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal ShippingCost { get; set; }
    public decimal Total { get; set; }
    public required string Currency { get; set; }
    public required CustomerInfo Customer { get; set; }
    public FulfillmentMethod FulfillmentMethod { get; set; }
    public ShippingAddress? ShippingAddress { get; set; }
    public string? PickupWarehouseId { get; set; }
    public bool CanConfirm { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }

    /// <summary>Un preview se usa una sola vez: se marca dentro de la transacción de la orden.</summary>
    public DateTime? UsedAt { get; set; }
}

public sealed class Order
{
    public const string StatusConfirmed = "CONFIRMED";

    public Guid OrderId { get; set; }

    /// <summary>MN-000123: número de la secuencia order_number_seq formateado con <see cref="OrderNumbers.Format"/>.</summary>
    public required string OrderNumber { get; set; }

    public Guid SessionId { get; set; }
    public Guid PreviewId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public required string Status { get; set; }
    public required string CustomerName { get; set; }
    public required string CustomerEmail { get; set; }
    public required string CustomerPhone { get; set; }
    public FulfillmentMethod FulfillmentMethod { get; set; }
    public ShippingAddress? ShippingAddress { get; set; }
    public string? PickupWarehouseId { get; set; }
    public Warehouse? PickupWarehouse { get; set; }
    public decimal Subtotal { get; set; }
    public decimal ShippingCost { get; set; }
    public decimal Total { get; set; }
    public required string Currency { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<OrderItem> Items { get; set; } = [];
}

/// <summary>Snapshot de precio, nombre y SKU al momento de la compra.</summary>
public sealed class OrderItem
{
    public Guid OrderItemId { get; set; }
    public Guid OrderId { get; set; }
    public required string ProductId { get; set; }
    public required string Sku { get; set; }
    public required string ProductName { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
    public List<OrderAllocation> Allocations { get; set; } = [];
}

/// <summary>De qué depósito salió cada unidad (RF-15).</summary>
public sealed class OrderAllocation
{
    public Guid OrderItemId { get; set; }
    public required string WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public int Quantity { get; set; }
}

internal sealed class CheckoutPreviewConfiguration : IEntityTypeConfiguration<CheckoutPreview>
{
    public void Configure(EntityTypeBuilder<CheckoutPreview> b)
    {
        b.ToTable("checkout_previews");
        b.HasKey(x => x.PreviewId);
        b.HasIndex(x => x.SessionId);
        b.HasOne<ShoppingCart>().WithMany().HasForeignKey(x => x.CartId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.PickupWarehouseId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Subtotal).HasPrecision(10, 2);
        b.Property(x => x.ShippingCost).HasPrecision(10, 2);
        b.Property(x => x.Total).HasPrecision(10, 2);
        b.Property(x => x.Currency).HasMaxLength(3);
        b.Property(x => x.FulfillmentMethod).HasFulfillmentMethodConversion();

        b.OwnsMany(x => x.Lines, l =>
        {
            l.ToJson("lines");
            l.Property(p => p.UnitPrice).HasPrecision(10, 2);
        });
        b.OwnsOne(x => x.Customer, c => c.ToJson("customer"));
        b.OwnsOne(x => x.ShippingAddress, a => a.ToJson("shipping_address"));
    }
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> b)
    {
        b.ToTable("orders");
        b.HasKey(x => x.OrderId);
        b.HasIndex(x => x.OrderNumber).IsUnique();
        b.HasIndex(x => x.IdempotencyKey).IsUnique();
        // Un preview genera como máximo una orden (refuerza el uso único).
        b.HasIndex(x => x.PreviewId).IsUnique();
        b.HasIndex(x => new { x.SessionId, x.CreatedAt });
        b.HasOne<CheckoutPreview>().WithMany().HasForeignKey(x => x.PreviewId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.PickupWarehouse).WithMany().HasForeignKey(x => x.PickupWarehouseId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Subtotal).HasPrecision(10, 2);
        b.Property(x => x.ShippingCost).HasPrecision(10, 2);
        b.Property(x => x.Total).HasPrecision(10, 2);
        b.Property(x => x.Currency).HasMaxLength(3);
        b.Property(x => x.FulfillmentMethod).HasFulfillmentMethodConversion();
        b.OwnsOne(x => x.ShippingAddress, a => a.ToJson("shipping_address"));
        b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> b)
    {
        b.ToTable("order_items", t => t.HasCheckConstraint("ck_order_items_quantity", "quantity > 0"));
        b.HasKey(x => x.OrderItemId);
        b.HasIndex(x => x.OrderId);
        // Sin navegación: la línea es un snapshot y el producto podría pasar a inactivo.
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.UnitPrice).HasPrecision(10, 2);
        b.Property(x => x.LineTotal).HasPrecision(10, 2);
        b.HasMany(x => x.Allocations).WithOne().HasForeignKey(x => x.OrderItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OrderAllocationConfiguration : IEntityTypeConfiguration<OrderAllocation>
{
    public void Configure(EntityTypeBuilder<OrderAllocation> b)
    {
        b.ToTable("order_allocations", t => t.HasCheckConstraint("ck_order_allocations_quantity", "quantity > 0"));
        b.HasKey(x => new { x.OrderItemId, x.WarehouseId });
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// Número de orden visible (D13). El número sale de una secuencia de Postgres: nunca se repite aunque
/// haya compras simultáneas y no bloquea; si una compra falla después de pedirlo, queda un hueco.
/// El formato se arma en C# y no en SQL porque lpad recorta los números de más de 6 dígitos.
/// </summary>
public static class OrderNumbers
{
    public const string SequenceName = "order_number_seq";
    public const string Prefix = "MN-";

    /// <summary>1 → MN-000001; con más de 6 dígitos no recorta: 1000000 → MN-1000000.</summary>
    public static string Format(long number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        return Prefix + number.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>Pide el siguiente número a la secuencia. Llamarlo dentro de la transacción de la orden.</summary>
    public static async Task<string> NextAsync(MercaNovaDbContext db, CancellationToken cancellationToken)
    {
        var number = await db.Database
            .SqlQueryRaw<long>($"SELECT nextval('{SequenceName}') AS \"Value\"")
            .SingleAsync(cancellationToken);
        return Format(number);
    }
}

internal static class FulfillmentMethodConversion
{
    public static PropertyBuilder<FulfillmentMethod> HasFulfillmentMethodConversion(this PropertyBuilder<FulfillmentMethod> property) =>
        property
            .HasConversion(v => FulfillmentMethodNames.ToName(v), v => FulfillmentMethodNames.Parse(v))
            .HasMaxLength(16);
}
