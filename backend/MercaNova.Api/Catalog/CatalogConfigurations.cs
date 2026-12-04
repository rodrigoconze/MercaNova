using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MercaNova.Api.Catalog;

internal sealed class BrandConfiguration : IEntityTypeConfiguration<Brand>
{
    public void Configure(EntityTypeBuilder<Brand> b)
    {
        b.ToTable("brands");
        b.HasKey(x => x.BrandId);
    }
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("categories");
        b.HasKey(x => x.CategoryId);
        b.HasIndex(x => x.Name).IsUnique();
        b.HasMany(x => x.Subcategories).WithOne().HasForeignKey(x => x.CategoryId);
    }
}

internal sealed class SubcategoryConfiguration : IEntityTypeConfiguration<Subcategory>
{
    public void Configure(EntityTypeBuilder<Subcategory> b)
    {
        b.ToTable("subcategories");
        b.HasKey(x => x.SubcategoryId);
        b.HasIndex(x => new { x.CategoryId, x.Name }).IsUnique();
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("products", t =>
        {
            t.HasCheckConstraint("ck_products_rating", "rating IS NULL OR (rating >= 0 AND rating <= 5)");
        });
        b.HasKey(x => x.ProductId);
        b.HasIndex(x => x.Sku).IsUnique();
        b.HasIndex(x => x.Active);

        b.HasOne(x => x.Brand).WithMany().HasForeignKey(x => x.BrandId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.CategoryId);
        b.HasIndex(x => x.BrandId);

        b.Property(x => x.WeightKg).HasPrecision(8, 3);
        b.Property(x => x.WidthCm).HasPrecision(8, 2);
        b.Property(x => x.HeightCm).HasPrecision(8, 2);
        b.Property(x => x.DepthCm).HasPrecision(8, 2);
        b.Property(x => x.Rating).HasPrecision(3, 2);

        // Full-text sobre los textos en inglés del dataset. Los arrays (tags, key_features) no entran
        // porque array_to_string no es inmutable y Postgres no lo admite en columnas generadas;
        // su contenido ya aparece en name/description. Subcategory tampoco: en auriculares contradice
        // las specs (D4, D5) y haría que "true wireless" encuentre productos que no lo son.
        b.HasGeneratedTsVectorColumn(
                x => x.SearchVector,
                "english",
                x => new { x.Name, x.ShortDescription, x.Description })
            .HasIndex(x => x.SearchVector)
            .HasMethod("GIN");

        b.HasMany(x => x.Specs).WithOne().HasForeignKey(x => x.ProductId);
        b.HasOne(x => x.Price).WithOne().HasForeignKey<Price>(x => x.ProductId);
        b.HasMany(x => x.Inventory).WithOne(x => x.Product).HasForeignKey(x => x.ProductId);
        b.HasMany(x => x.Relations).WithOne().HasForeignKey(x => x.ProductId);

        b.HasQueryFilter(QueryFilters.ActiveProducts, x => x.Active);
    }
}

internal sealed class ProductSpecConfiguration : IEntityTypeConfiguration<ProductSpec>
{
    public void Configure(EntityTypeBuilder<ProductSpec> b)
    {
        b.ToTable("product_specs");
        b.HasKey(x => new { x.ProductId, x.AttributeName });
        b.Ignore(x => x.HasValue);
    }
}

internal sealed class PriceConfiguration : IEntityTypeConfiguration<Price>
{
    public void Configure(EntityTypeBuilder<Price> b)
    {
        b.ToTable("prices", t =>
        {
            t.HasCheckConstraint("ck_prices_non_negative", "list_price >= 0 AND current_price >= 0");
            t.HasCheckConstraint("ck_prices_discount", "discount_percent >= 0 AND discount_percent <= 100");
        });
        b.HasKey(x => x.ProductId);
        b.Property(x => x.Currency).HasMaxLength(3);
        b.Property(x => x.ListPrice).HasPrecision(10, 2);
        b.Property(x => x.CurrentPrice).HasPrecision(10, 2);
    }
}

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> b)
    {
        b.ToTable("warehouses");
        b.HasKey(x => x.WarehouseId);
    }
}

internal sealed class InventoryConfiguration : IEntityTypeConfiguration<Inventory>
{
    public void Configure(EntityTypeBuilder<Inventory> b)
    {
        b.ToTable("inventory", t =>
        {
            t.HasCheckConstraint("ck_inventory_non_negative", "on_hand_qty >= 0 AND reserved_qty >= 0 AND available_qty >= 0");
            t.HasCheckConstraint("ck_inventory_available", "available_qty = on_hand_qty - reserved_qty");
        });
        // La PK (product_id, warehouse_id) es también el orden de bloqueo del checkout (D13).
        b.HasKey(x => new { x.ProductId, x.WarehouseId });
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductRelationConfiguration : IEntityTypeConfiguration<ProductRelation>
{
    public void Configure(EntityTypeBuilder<ProductRelation> b)
    {
        b.ToTable("product_relations");
        b.HasKey(x => new { x.ProductId, x.RelatedProductId, x.RelationType });
        b.HasOne(x => x.RelatedProduct).WithMany().HasForeignKey(x => x.RelatedProductId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Strength).HasPrecision(3, 2);
    }
}
