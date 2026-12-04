using MercaNova.Api.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector;

namespace MercaNova.Api.Search;

public sealed class SearchEmbeddings(
    IOptions<LlmOptions> llm,
    EmbeddingProfile profile,
    IServiceProvider services,
    ILogger<SearchEmbeddings> logger)
{
    public static string QueryInput(string query, EmbeddingProfile profile) => (UsesGeminiEmbedding2(profile), UsesNomic(profile)) switch
    {
        (true, _) => $"task: search result | query: {query}",
        (_, true) => $"search_query: {query}",
        _ => query,
    };

    public string DocumentInput(string title, string document) => (UsesGeminiEmbedding2(profile), UsesNomic(profile)) switch
    {
        (true, _) => $"title: {title} | text: {document}",
        (_, true) => $"search_document: {document}",
        _ => document,
    };

    private static bool UsesGeminiEmbedding2(EmbeddingProfile profile) =>
        !profile.UsesOllama && (profile.Model.StartsWith("gemini-embedding-2", StringComparison.Ordinal) ||
        profile.Model.StartsWith("models/gemini-embedding-2", StringComparison.Ordinal));

    private static bool UsesNomic(EmbeddingProfile profile) => profile.UsesOllama &&
        (profile.Model == "nomic-embed-text" || profile.Model.StartsWith("nomic-embed-text:", StringComparison.Ordinal));

    public async Task<Vector[]?> GenerateAsync(string[] inputs, CancellationToken cancellationToken, EmbeddingProfile? selected = null)
    {
        var active = selected ?? profile;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(llm.Value.TimeoutSeconds));

        try
        {
            var generator = services.GetRequiredKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(active.Provider);
            var results = await generator.GenerateAsync(inputs, cancellationToken: timeout.Token);
            if (results.Count != inputs.Length)
            {
                logger.LogWarning("Embedding model {Model} returned an unexpected number of vectors", active.IndexKey);
                return null;
            }

            var vectors = new Vector[results.Count];
            for (var index = 0; index < results.Count; index++)
            {
                var values = results[index].Vector.ToArray();
                if (values.Length != active.Dimensions || !Array.TrueForAll(values, float.IsFinite) || Array.TrueForAll(values, value => value == 0))
                {
                    logger.LogWarning("Embedding model {Model} returned an invalid vector; expected {Dimensions} dimensions", active.IndexKey, active.Dimensions);
                    return null;
                }

                vectors[index] = new Vector(values);
            }

            return vectors;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Registrar solo el tipo: la respuesta del proveedor puede contener datos de la request.
            logger.LogWarning("Embedding request failed for model {Model}: {FailureType}", active.IndexKey, exception.GetType().Name);
            return null;
        }
    }
}
