using MercaNova.Api.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pgvector;

namespace MercaNova.Api.Search;

public sealed class ProductEmbedding
{
    public required string ProductId { get; init; }
    public required string Model { get; init; }
    public required int Dimensions { get; init; }
    public required string ContentHash { get; init; }
    public required string DocumentText { get; init; }
    public required Vector Embedding { get; init; }
    public required DateTime UpdatedAt { get; init; }
}

internal sealed class ProductEmbeddingConfiguration : IEntityTypeConfiguration<ProductEmbedding>
{
    public void Configure(EntityTypeBuilder<ProductEmbedding> builder)
    {
        builder.HasKey(embedding => new { embedding.ProductId, embedding.Model });
        builder.HasOne<Product>().WithMany().HasForeignKey(embedding => embedding.ProductId);
        builder.Property(embedding => embedding.Embedding).HasColumnType("vector");
        builder.ToTable("product_embeddings", table =>
            table.HasCheckConstraint("ck_product_embeddings_dimensions", "dimensions = vector_dims(embedding)"));
    }
}
