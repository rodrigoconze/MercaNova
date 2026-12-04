using MercaNova.Api.Configuration;
using MercaNova.Api.Search;
using Microsoft.Extensions.Options;
using Npgsql;

namespace MercaNova.Api.Observability;

/// <summary>Respuesta de GET /api/health (schema Health del contrato).</summary>
public sealed record HealthResponse(
    string Status,
    bool Database,
    bool LlmConfigured,
    string LlmProvider,
    IReadOnlyList<string> ChatProviders,
    bool VoiceConfigured,
    int ProductsIndexed,
    int ProductsTotal);

public static class HealthReport
{
    public const string Ok = "ok";
    public const string Degraded = "degraded";

    /// <summary>
    /// "ok" solo si hay base y LLM configurado. Sin LLM la app sigue funcionando en modo degradado
    /// (catálogo, carrito y compra), por eso no es un error.
    /// </summary>
    public static string ComputeStatus(bool database, bool llmConfigured) =>
        database && llmConfigured ? Ok : Degraded;

    public static bool IsLlmConfigured(LlmOptions llm, GeminiOptions gemini, OllamaOptions ollama) =>
        llm.Provider switch
        {
            LlmProviders.Gemini => gemini.HasApiKey,
            LlmProviders.Ollama => ollama.IsConfigured,
            _ => false,
        };
}

public static class HealthEndpoints
{
    private static readonly TimeSpan DatabaseCheckTimeout = TimeSpan.FromSeconds(3);

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", async (
            NpgsqlDataSource dataSource,
            IOptions<LlmOptions> llm,
            IOptions<GeminiOptions> gemini,
            IOptions<OllamaOptions> ollama,
            EmbeddingProfile profile,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("Health");
            var counts = await ReadCatalogCountsAsync(dataSource, profile.IndexKey, profile.Dimensions, logger, cancellationToken);
            var database = counts is not null;
            var llmConfigured = HealthReport.IsLlmConfigured(llm.Value, gemini.Value, ollama.Value);
            var chatProviders = new List<string>(2);
            if (gemini.Value.HasApiKey)
            {
                chatProviders.Add(LlmProviders.Gemini);
            }
            if (ollama.Value.IsChatConfigured)
            {
                chatProviders.Add(LlmProviders.Ollama);
            }

            var response = new HealthResponse(
                HealthReport.ComputeStatus(database, llmConfigured),
                database,
                llmConfigured,
                llm.Value.Provider,
                chatProviders,
                gemini.Value.HasTranscriptionConfiguration,
                ProductsIndexed: counts?.Indexed ?? 0,
                ProductsTotal: counts?.Total ?? 0);

            // 503 sin base: el healthcheck de docker compose necesita distinguirlo.
            return database
                ? Results.Ok(response)
                : Results.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable);
        })
        .WithName("GetHealth");

        return app;
    }

    private static async Task<(int Indexed, int Total)?> ReadCatalogCountsAsync(
        NpgsqlDataSource dataSource, string embeddingModel, int dimensions, ILogger logger, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DatabaseCheckTimeout);
        try
        {
            await using var command = dataSource.CreateCommand("""
                SELECT count(e.product_id)::int, count(*)::int
                FROM products p
                LEFT JOIN product_embeddings e
                    ON e.product_id = p.product_id AND e.model = @model AND e.dimensions = @dimensions
                WHERE p.active
                """);
            command.Parameters.AddWithValue("model", embeddingModel);
            command.Parameters.AddWithValue("dimensions", dimensions);
            await using var reader = await command.ExecuteReaderAsync(timeout.Token);
            await reader.ReadAsync(timeout.Token);
            return (reader.GetInt32(0), reader.GetInt32(1));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is (NpgsqlException or OperationCanceledException or TimeoutException))
        {
            logger.LogWarning(ex, "Database health check failed");
            return null;
        }
    }
}
