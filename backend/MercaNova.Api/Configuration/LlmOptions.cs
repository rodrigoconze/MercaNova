using System.ComponentModel.DataAnnotations;

namespace MercaNova.Api.Configuration;

/// <summary>
/// Proveedor y parámetros comunes del LLM (decisión D3). Se configura con variables de entorno
/// (ver .env.example); docker-compose las traduce a las secciones Llm, Gemini y Ollama.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    [Required, RegularExpression("^(gemini|ollama)$", ErrorMessage = "Llm:Provider debe ser 'gemini' u 'ollama'.")]
    public string Provider { get; set; } = LlmProviders.Gemini;

    [Range(0.0, 2.0)]
    public double Temperature { get; set; } = 0.2;

    [Range(0, 5)]
    public int MaxRetries { get; set; } = 2;

    [Range(1, 300)]
    public int TimeoutSeconds { get; set; } = 30;
}

public static class LlmProviders
{
    public const string Gemini = "gemini";
    public const string Ollama = "ollama";
}

public sealed class GeminiOptions
{
    public const string SectionName = "Gemini";

    public string? ApiKey { get; set; }
    public string ChatModel { get; set; } = "gemini-4-hydrogen";
    public string? FallbackChatModel { get; set; } = "gemini-3.5-flash-lite";
    public string EmbeddingModel { get; set; } = "gemini-embedding-2";
    public int EmbeddingDimensions { get; set; } = 768;
    public string TranscriptionModel { get; set; } = "gemini-3.5-transcribe";

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);
    public bool HasTranscriptionConfiguration => HasApiKey && !string.IsNullOrWhiteSpace(TranscriptionModel);
}

public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";

    public string BaseUrl { get; set; } = "http://ollama:11434";
    public string ChatModel { get; set; } = "llama3.1";
    public string? FallbackChatModel { get; set; }
    public string EmbeddingModel { get; set; } = "nomic-embed-text";
    public int EmbeddingDimensions { get; set; } = 768;

    public Uri? Endpoint =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : null;

    public bool IsChatConfigured => Endpoint is not null && !string.IsNullOrWhiteSpace(ChatModel);

    public bool IsConfigured => IsChatConfigured && !string.IsNullOrWhiteSpace(EmbeddingModel) && EmbeddingDimensions > 0;
}
