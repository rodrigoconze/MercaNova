using MercaNova.Api.Catalog;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;

namespace MercaNova.Api.Search;

public sealed class SemanticProductSearch(
    MercaNovaDbContext db,
    EmbeddingProfile profile,
    SearchEmbeddings embeddings,
    ILogger<SemanticProductSearch> logger)
{
    public async Task<IQueryable<SemanticProductMatch>?> TryRankAsync(
        IQueryable<Product> candidates, string text, CancellationToken cancellationToken, string? provider = null)
    {
        var active = profile.ForProvider(provider);
        if (!active.Enabled)
        {
            return null;
        }

        var indexed = db.ProductEmbeddings.AsNoTracking()
            .Where(row => row.Model == active.IndexKey && row.Dimensions == active.Dimensions);

        // Mientras se está generando el índice, el catálogo conserva todos sus resultados de texto.
        if (!await indexed.AnyAsync(cancellationToken) ||
            await db.Products.AnyAsync(product => !indexed.Any(row => row.ProductId == product.ProductId), cancellationToken))
        {
            return null;
        }

        var queryVectors = await embeddings.GenerateAsync([SearchEmbeddings.QueryInput(text, active)], cancellationToken, active);
        if (queryVectors is null)
        {
            logger.LogWarning("Semantic search fell back to full-text for model {Model}", active.IndexKey);
            return null;
        }

        var query = queryVectors[0];
        return candidates.Join(indexed, product => product.ProductId, row => row.ProductId,
            (product, row) => new SemanticProductMatch
            {
                Product = product,
                Distance = row.Embedding.CosineDistance(query),
            });
    }
}

public sealed class SemanticProductMatch
{
    public required Product Product { get; init; }
    public required double Distance { get; init; }
}
