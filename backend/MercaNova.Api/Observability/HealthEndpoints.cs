using MercaNova.Api.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

namespace MercaNova.Api.Observability;

/// <summary>Respuesta de GET /api/health (schema Health del contrato).</summary>
public sealed record HealthResponse(
    string Status,
    bool Database,
    bool LlmConfigured,
    string LlmProvider,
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
            LlmProviders.Ollama => Uri.TryCreate(ollama.BaseUrl, UriKind.Absolute, out _),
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
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("Health");
            var database = await CanConnectAsync(dataSource, logger, cancellationToken);
            var llmConfigured = HealthReport.IsLlmConfigured(llm.Value, gemini.Value, ollama.Value);

            // Los conteos de productos se completan cuando exista el catálogo.
            var response = new HealthResponse(
                HealthReport.ComputeStatus(database, llmConfigured),
                database,
                llmConfigured,
                llm.Value.Provider,
                ProductsIndexed: 0,
                ProductsTotal: 0);

            // 503 sin base: el healthcheck de docker compose necesita distinguirlo.
            return database
                ? Results.Ok(response)
                : Results.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable);
        })
        .WithName("GetHealth");

        return app;
    }

    private static async Task<bool> CanConnectAsync(
        NpgsqlDataSource dataSource, ILogger logger, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DatabaseCheckTimeout);
        try
        {
            await using var command = dataSource.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync(timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is NpgsqlException or OperationCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Database health check failed");
            return false;
        }
    }
}
