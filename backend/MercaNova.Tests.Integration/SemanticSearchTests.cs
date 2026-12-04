using System.Net.Http.Json;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using MercaNova.Api.Configuration;
using MercaNova.Api.Observability;
using MercaNova.Api.Persistence;
using MercaNova.Api.Search;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace MercaNova.Tests.Integration;

public class SemanticSearchTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetProducts_CompleteIndex_RanksAndAppliesCurrentPriceAndStock()
    {
        var generator = new FakeGenerator();
        await using var factory = await CreateFactoryAsync(generator);
        using var client = CreateSessionClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MercaNovaDbContext>();
        var ids = await db.Products.Where(product => product.CategoryId == "CAT03")
            .OrderBy(product => product.ProductId).Select(product => product.ProductId).Take(3).ToListAsync(Ct);
        await db.Prices.Where(price => db.Products.Any(product => product.ProductId == price.ProductId && product.CategoryId == "CAT03"))
            .ExecuteUpdateAsync(setters => setters.SetProperty(price => price.ListPrice, 450m).SetProperty(price => price.CurrentPrice, 400m), Ct);
        await db.Prices.Where(price => ids.Contains(price.ProductId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(price => price.CurrentPrice, 200m), Ct);
        await db.Inventory.Where(stock => ids.Contains(stock.ProductId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(stock => stock.OnHandQty, 2)
                .SetProperty(stock => stock.ReservedQty, 0).SetProperty(stock => stock.AvailableQty, 2), Ct);
        await db.Products.Where(product => product.ProductId == ids[1])
            .ExecuteUpdateAsync(setters => setters.SetProperty(product => product.Description, "preferred embedding"), Ct);
        await db.Inventory.Where(stock => stock.ProductId == ids[2])
            .ExecuteUpdateAsync(setters => setters.SetProperty(stock => stock.OnHandQty, 0).SetProperty(stock => stock.AvailableQty, 0), Ct);
        await scope.ServiceProvider.GetRequiredService<ProductEmbeddingIndexer>().IndexAsync(Ct);

        const string url = "/api/products?q=semantic+query+without+lexical+matches&category=CAT03&maxPrice=200&inStock=true";
        using var response = await client.GetAsync(url, Ct);
        var page = await ShopApi.ReadAsync<ProductPageDto>(response);
        Assert.Equal(SearchModes.Semantic, Assert.Single(response.Headers.GetValues(CatalogEndpoints.SearchModeHeader)));
        Assert.Equal(new[] { ids[1], ids[0] }, page.Items.Select(item => item.ProductId));

        await db.Prices.Where(price => price.ProductId == ids[1])
            .ExecuteUpdateAsync(setters => setters.SetProperty(price => price.CurrentPrice, 201m), Ct);
        var updated = await client.GetFromJsonAsync<ProductPageDto>(url, Ct);
        Assert.Equal(ids[0], Assert.Single(updated!.Items).ProductId);
    }

    [Fact]
    public async Task IndexAsync_UnchangedDocuments_SkipsGenerationAndReportsCoverage()
    {
        var generator = new FakeGenerator();
        await using var factory = await CreateFactoryAsync(generator);
        using var client = CreateSessionClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var indexer = scope.ServiceProvider.GetRequiredService<ProductEmbeddingIndexer>();
        var initial = await indexer.IndexAsync(Ct);

        var repeated = await indexer.IndexAsync(Ct);
        var health = await client.GetFromJsonAsync<HealthResponse>("/api/health", Ct);

        Assert.True(initial > 0);
        Assert.Equal(0, repeated);
        Assert.Equal(initial, generator.InputCount);
        Assert.Equal(initial, health!.ProductsIndexed);
        Assert.Equal(initial, health.ProductsTotal);
    }

    [Fact]
    public async Task GetProducts_EmbeddingProviderFails_UsesFullText()
    {
        var generator = new FakeGenerator();
        await using var factory = await CreateFactoryAsync(generator);
        using var client = CreateSessionClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProductEmbeddingIndexer>().IndexAsync(Ct);
        generator.Fail = true;

        using var response = await client.GetAsync("/api/products?q=wireless", Ct);
        var page = await ShopApi.ReadAsync<ProductPageDto>(response);

        Assert.NotEmpty(page.Items);
        Assert.Equal(SearchModes.FullText, Assert.Single(response.Headers.GetValues(CatalogEndpoints.SearchModeHeader)));
    }

    [Fact]
    public async Task GetProducts_SwitchToOllama_UsesOnlyOllamaIndexEvenWithTheSameModelName()
    {
        var connectionString = await postgres.CreateDatabaseAsync(Ct);
        var geminiGenerator = new FakeGenerator();
        var ollamaGenerator = new FakeGenerator();
        await using var gemini = CreateFactory(geminiGenerator, connectionString, LlmProviders.Gemini, ollamaGenerator);
        await using var geminiScope = gemini.Services.CreateAsyncScope();
        var indexed = await geminiScope.ServiceProvider.GetRequiredService<ProductEmbeddingIndexer>().IndexAsync(Ct);
        Assert.True(indexed > 0);
        var catalog = geminiScope.ServiceProvider.GetRequiredService<CatalogService>();
        var filter = new ProductFilter("wireless");
        var localBefore = await catalog.SearchAsync(filter, ProductSort.Relevance, 1, 5, Ct, LlmProviders.Ollama);
        Assert.Equal(SearchModes.FullText, localBefore.SearchMode);
        Assert.Equal(indexed, geminiGenerator.InputCount);

        await using var ollama = CreateFactory(ollamaGenerator, connectionString, LlmProviders.Ollama);
        using var client = CreateSessionClient(ollama);
        await using var scope = ollama.Services.CreateAsyncScope();
        var healthBefore = await client.GetFromJsonAsync<HealthResponse>("/api/health", Ct);
        using var fallback = await client.GetAsync("/api/products?q=wireless", Ct);
        Assert.Equal(0, healthBefore!.ProductsIndexed);
        Assert.Equal(SearchModes.FullText, Assert.Single(fallback.Headers.GetValues(CatalogEndpoints.SearchModeHeader)));
        Assert.Equal(0, ollamaGenerator.InputCount);

        await scope.ServiceProvider.GetRequiredService<ProductEmbeddingIndexer>().IndexAsync(Ct);

        var healthAfter = await client.GetFromJsonAsync<HealthResponse>("/api/health", Ct);
        using var semantic = await client.GetAsync("/api/products?q=wireless", Ct);
        Assert.Equal(LlmProviders.Ollama, healthAfter!.LlmProvider);
        Assert.Equal(healthBefore.ProductsTotal, healthAfter.ProductsIndexed);
        Assert.Equal(SearchModes.Semantic, Assert.Single(semantic.Headers.GetValues(CatalogEndpoints.SearchModeHeader)));
        var localInputs = ollamaGenerator.InputCount;
        var localAfter = await catalog.SearchAsync(filter, ProductSort.Relevance, 1, 5, Ct, LlmProviders.Ollama);
        Assert.Equal(SearchModes.Semantic, localAfter.SearchMode);
        Assert.Equal(localInputs + 1, ollamaGenerator.InputCount);
        Assert.Equal(indexed, geminiGenerator.InputCount);
        var keys = await scope.ServiceProvider.GetRequiredService<MercaNovaDbContext>().ProductEmbeddings
            .Select(row => row.Model).Distinct().OrderBy(key => key).ToListAsync(Ct);
        Assert.Equal(new[] { "fake-embedding", "ollama:fake-embedding" }, keys);
    }

    private async Task<WebApplicationFactory<Program>> CreateFactoryAsync(FakeGenerator generator) =>
        CreateFactory(generator, await postgres.CreateDatabaseAsync(Ct), LlmProviders.Gemini);

    private static WebApplicationFactory<Program> CreateFactory(
        FakeGenerator generator, string connectionString, string provider, FakeGenerator? local = null)
    {
        return new MercaNovaApiFactory(connectionString, geminiApiKey: "test-key", datasetPath: TestData.DatasetPath)
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Llm:Provider", provider);
                builder.UseSetting("Gemini:EmbeddingModel", "fake-embedding");
                builder.UseSetting("Gemini:EmbeddingDimensions", "3");
                builder.UseSetting("Ollama:EmbeddingModel", "fake-embedding");
                builder.UseSetting("Ollama:EmbeddingDimensions", "3");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAllKeyed<IEmbeddingGenerator<string, Embedding<float>>>(provider);
                    services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(provider, generator);
                    if (local is not null)
                    {
                        services.RemoveAllKeyed<IEmbeddingGenerator<string, Embedding<float>>>(LlmProviders.Ollama);
                        services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(LlmProviders.Ollama, local);
                    }
                    var worker = services.Single(service => service.ServiceType == typeof(IHostedService)
                        && service.ImplementationType == typeof(ProductEmbeddingWorker));
                    services.Remove(worker);
                });
            });
    }

    private static HttpClient CreateSessionClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Session.HeaderName, Guid.NewGuid().ToString());
        return client;
    }

    private sealed class FakeGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public int InputCount { get; private set; }
        public bool Fail { get; set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Fail)
            {
                throw new HttpRequestException("Simulated unavailable provider");
            }

            var vectors = new GeneratedEmbeddings<Embedding<float>>();
            foreach (var value in values)
            {
                InputCount++;
                float[] vector = value.Contains("preferred embedding", StringComparison.Ordinal) ||
                    !value.StartsWith("Name:", StringComparison.Ordinal) ? [1, 0, 0] : [0, 1, 0];
                vectors.Add(new Embedding<float>(vector));
            }

            return Task.FromResult(vectors);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
