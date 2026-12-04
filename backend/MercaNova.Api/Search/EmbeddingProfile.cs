using MercaNova.Api.Configuration;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Search;

public sealed class EmbeddingProfile(IOptions<LlmOptions> llm, IOptions<GeminiOptions> gemini, IOptions<OllamaOptions> ollama)
{
    private string? SelectedProvider { get; init; }
    public string Provider => SelectedProvider ?? llm.Value.Provider;
    public bool UsesOllama => Provider == LlmProviders.Ollama;
    public string Model => UsesOllama ? ollama.Value.EmbeddingModel : gemini.Value.EmbeddingModel;
    public int Dimensions => UsesOllama ? ollama.Value.EmbeddingDimensions : gemini.Value.EmbeddingDimensions;
    public bool Enabled => UsesOllama ? ollama.Value.IsConfigured : gemini.Value.HasApiKey;

    // Gemini conserva las claves de las filas existentes. El prefijo reserva otro espacio para Ollama.
    public string IndexKey => UsesOllama ? $"ollama:{Model}" : Model;

    public EmbeddingProfile ForProvider(string? provider) => provider is null || provider == Provider
        ? this
        : new EmbeddingProfile(llm, gemini, ollama) { SelectedProvider = provider };
}
