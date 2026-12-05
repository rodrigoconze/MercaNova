using MercaNova.Api.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MercaNova.Api.Cart;

/// <summary>
/// Carrito de una sesión (D12). No guarda precios: se leen los actuales en cada respuesta (regla 1).
/// </summary>
public sealed class ShoppingCart
{
    public const int MinQuantity = 1;
    public const int MaxQuantity = 10;

    public Guid CartId { get; set; }
    public Guid SessionId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<CartItem> Items { get; set; } = [];

    internal void MarkChanged(DateTime now)
    {
        // PostgreSQL guarda timestamps con precisión de microsegundos.
        const int ticksPerMicrosecond = 10;
        var storedNow = now.AddTicks(-(now.Ticks % ticksPerMicrosecond));
        UpdatedAt = storedNow > UpdatedAt ? storedNow : UpdatedAt.AddTicks(ticksPerMicrosecond);
    }
}

public sealed class CartItem
{
    public Guid CartId { get; set; }
    public required string ProductId { get; set; }

    /// <summary>
    /// El filtro de activos también aplica a esta navegación: para detectar un producto que pasó a
    /// inactivo (issue PRODUCT_INACTIVE) hay que consultar con IgnoreQueryFilters.
    /// </summary>
    public Product Product { get; set; } = null!;

    public int Quantity { get; set; }
    public DateTime AddedAt { get; set; }
}

internal sealed class ShoppingCartConfiguration : IEntityTypeConfiguration<ShoppingCart>
{
    public void Configure(EntityTypeBuilder<ShoppingCart> b)
    {
        b.ToTable("carts");
        b.HasKey(x => x.CartId);
        b.HasIndex(x => x.SessionId).IsUnique();
        b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.CartId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CartItemConfiguration : IEntityTypeConfiguration<CartItem>
{
    public void Configure(EntityTypeBuilder<CartItem> b)
    {
        b.ToTable("cart_items", t => t.HasCheckConstraint(
            "ck_cart_items_quantity",
            $"quantity BETWEEN {ShoppingCart.MinQuantity} AND {ShoppingCart.MaxQuantity}"));
        b.HasKey(x => new { x.CartId, x.ProductId });
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
