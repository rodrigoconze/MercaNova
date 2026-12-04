using MercaNova.Api.Assistant;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Checkout;
using MercaNova.Api.Search;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Persistence;

public sealed class MercaNovaDbContext(DbContextOptions<MercaNovaDbContext> options) : DbContext(options)
{
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Subcategory> Subcategories => Set<Subcategory>();

    /// <summary>Solo productos activos (filtro <see cref="QueryFilters.ActiveProducts"/>), salvo con IgnoreQueryFilters.</summary>
    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductSpec> ProductSpecs => Set<ProductSpec>();
    public DbSet<Price> Prices => Set<Price>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Inventory> Inventory => Set<Inventory>();
    public DbSet<ProductRelation> ProductRelations => Set<ProductRelation>();
    public DbSet<ShoppingCart> Carts => Set<ShoppingCart>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<CheckoutPreview> CheckoutPreviews => Set<CheckoutPreview>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderAllocation> OrderAllocations => Set<OrderAllocation>();
    public DbSet<ProductEmbedding> ProductEmbeddings => Set<ProductEmbedding>();
    internal DbSet<Conversation> Conversations => Set<Conversation>();
    internal DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();
    internal DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    internal DbSet<AgentStep> AgentSteps => Set<AgentStep>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.HasSequence<long>(OrderNumbers.SequenceName);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(MercaNovaDbContext).Assembly);
        // Las fechas son DateTime en UTC: Npgsql las mapea a timestamptz y rechaza Kind distinto de Utc.
        modelBuilder.ApplySnakeCaseNames();
    }
}

/// <summary>Filtros globales con nombre (EF Core 10): se pueden ignorar de a uno con IgnoreQueryFilters([nombre]).</summary>
public static class QueryFilters
{
    /// <summary>
    /// Regla 5: los inactivos no se muestran, buscan, recomiendan ni venden. El filtro va en SQL para
    /// toda consulta sobre productos; ignorarlo solo en la importación y donde haga falta detectar un
    /// producto que pasó a inactivo (p. ej. una línea del carrito).
    /// </summary>
    public const string ActiveProducts = "ActiveProducts";
}
