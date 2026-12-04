using Google.GenAI;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;

namespace MercaNova.Api.Search;

public static class SearchModule
{
    public static IServiceCollection AddSearchModule(this IServiceCollection services)
    {
        services.AddSingleton<EmbeddingProfile>();
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<GeminiOptions>>().Value;
            if (!options.HasApiKey)
            {
                throw new InvalidOperationException("Gemini no está configurado como proveedor.");
            }

            return new Client(apiKey: options.ApiKey);
        });
        services.AddKeyedSingleton<IChatClient>(LlmProviders.Ollama, (sp, _) =>
        {
            var options = sp.GetRequiredService<IOptions<OllamaOptions>>().Value;
            return new OllamaApiClient(OllamaEndpoint(options), options.ChatModel);
        });
        services.AddKeyedSingleton<IChatClient>(LlmProviders.Gemini, (sp, _) =>
        {
            var gemini = sp.GetRequiredService<IOptions<GeminiOptions>>().Value;
            return new GeminiAgentClient(sp.GetRequiredService<Client>().AsIChatClient(gemini.ChatModel));
        });
        services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(LlmProviders.Ollama, (sp, _) =>
        {
            var options = sp.GetRequiredService<IOptions<OllamaOptions>>().Value;
            return new OllamaApiClient(OllamaEndpoint(options), options.EmbeddingModel);
        });
        services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(LlmProviders.Gemini, (sp, _) =>
        {
            var options = sp.GetRequiredService<IOptions<GeminiOptions>>().Value;
            return sp.GetRequiredService<Client>().AsIEmbeddingGenerator(options.EmbeddingModel, options.EmbeddingDimensions);
        });
        services.AddScoped<SearchEmbeddings>();
        services.AddScoped<ProductEmbeddingIndexer>();
        services.AddScoped<SemanticProductSearch>();
        services.AddHostedService<ProductEmbeddingWorker>();
        return services;
    }

    private static Uri OllamaEndpoint(OllamaOptions options) =>
        options.Endpoint ?? throw new InvalidOperationException("La URL de Ollama debe ser absoluta y usar HTTP o HTTPS.");
}
