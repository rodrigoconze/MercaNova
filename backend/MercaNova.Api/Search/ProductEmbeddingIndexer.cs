using System.Diagnostics;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Search;

internal sealed class ProductEmbeddingIndexer(
    MercaNovaDbContext db,
    EmbeddingProfile profile,
    SearchEmbeddings embeddings,
    ILogger<ProductEmbeddingIndexer> logger)
{
    private const int BatchSize = 16;

    public async Task<int> IndexAsync(CancellationToken cancellationToken)
    {
        if (!profile.Enabled)
        {
            return 0;
        }

        var started = Stopwatch.GetTimestamp();
        var products = await db.Products.AsNoTracking()
            .Include(product => product.Brand)
            .Include(product => product.Category)
            .Include(product => product.Specs)
            .OrderBy(product => product.ProductId)
            .ToListAsync(cancellationToken);
        var hashes = await db.ProductEmbeddings.AsNoTracking()
            .Where(row => row.Model == profile.IndexKey && row.Dimensions == profile.Dimensions)
            .ToDictionaryAsync(row => row.ProductId, row => row.ContentHash, cancellationToken);
        var pending = products.Select(product =>
        {
            var document = embeddings.DocumentInput(product.Name, ProductDocument.Create(product));
            return (product.ProductId, Document: document, Hash: ProductDocument.Hash(document));
        }).Where(item => !hashes.TryGetValue(item.ProductId, out var hash) || hash != item.Hash);

        var written = 0;
        foreach (var batch in pending.Chunk(BatchSize))
        {
            var vectors = await embeddings.GenerateAsync(batch.Select(item => item.Document).ToArray(), cancellationToken);
            if (vectors is null)
            {
                break;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var batchWrites = 0;
            for (var index = 0; index < batch.Length; index++)
            {
                var item = batch[index];
                var writtenAt = DateTime.UtcNow;
                batchWrites += await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO product_embeddings
                        (product_id, model, dimensions, content_hash, document_text, embedding, updated_at)
                    VALUES
                        ({item.ProductId}, {profile.IndexKey}, {profile.Dimensions}, {item.Hash},
                            {item.Document}, {vectors[index]}, {writtenAt})
                    ON CONFLICT (product_id, model) DO UPDATE SET
                        dimensions = EXCLUDED.dimensions,
                        content_hash = EXCLUDED.content_hash,
                        document_text = EXCLUDED.document_text,
                        embedding = EXCLUDED.embedding,
                        updated_at = EXCLUDED.updated_at
                    WHERE product_embeddings.content_hash <> EXCLUDED.content_hash
                        OR product_embeddings.dimensions <> EXCLUDED.dimensions
                    """, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            written += batchWrites;
        }

        logger.LogInformation("Product embedding indexing finished for {Model}: {ProcessedCount} stored, {ProductCount} active products in {ElapsedMs} ms",
            profile.IndexKey, written, products.Count, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return written;
    }
}

internal sealed class ProductEmbeddingWorker(IServiceScopeFactory scopeFactory, ILogger<ProductEmbeddingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var indexer = scope.ServiceProvider.GetRequiredService<ProductEmbeddingIndexer>();
            await indexer.IndexAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning("Product embedding index unavailable: {FailureType}", exception.GetType().Name);
        }
    }
}
