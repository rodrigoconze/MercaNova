using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MercaNova.Api.Assistant;
using MercaNova.Api.Cart;
using MercaNova.Api.Common;
using MercaNova.Api.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MercaNova.Tests.Integration;

public class AssistantEndpointsTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendMessage_SearchWithSpecFilter_PersistsGroundedReplyAndPrivateTrace()
    {
        var fake = new ScriptedClient(
            _ => Call("search_products", new Dictionary<string, object?>
            {
                ["query"] = "wireless",
                ["category"] = "Headphones",
                ["specFilters"] = new[] { new { name = "Wireless", value = "Yes" } },
            }),
            messages =>
            {
                var result = (JsonElement)messages.Last().Contents.OfType<FunctionResultContent>().Single().Result!;
                var product = result.GetProperty("products").EnumerateArray().First();
                return Reply("Encontré una opción inalámbrica con stock.", product.GetProperty("productId").GetString()!);
            });
        await using var factory = WithClient(fake);
        using var owner = SessionClient(factory);
        using var stranger = SessionClient(factory);
        var conversation = await CreateAsync(owner);
        var path = $"/api/conversations/{conversation}/messages";

        using var sent = await owner.PostAsJsonAsync(path, new SendMessageRequest("¿Tenés auriculares inalámbricos?", null), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        var messages = await owner.GetFromJsonAsync<ChatMessageDto[]>(path, Ct);
        var runPath = $"/api/agent-runs/{reply.RunId}";
        var trace = await owner.GetFromJsonAsync<AgentRunDto>(runPath, Ct);

        Assert.False(reply.Degraded);
        var product = Assert.Single(reply.Products);
        Assert.True(product.Availability.AvailableQty > 0);
        await using var lookup = fixture.CreateDbContext();
        Assert.Equal("Yes", await lookup.Db.ProductSpecs.Where(spec => spec.ProductId == product.ProductId &&
            spec.AttributeName == "Wireless").Select(spec => spec.ValueText).SingleAsync(Ct));
        Assert.NotNull(messages);
        Assert.Equal(new[] { "user", "assistant" }, messages.Select(message => message.Role));
        Assert.Equal(reply.RunId, messages[1].Reply!.RunId);
        Assert.Equal("final_answer", trace!.StopReason);
        var step = Assert.Single(trace.Steps, item => item.ToolName == "search_products");
        Assert.False(step.Args!.Value.TryGetProperty("query", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(runPath, Ct)).StatusCode);
    }

    [Fact]
    public async Task SendMessage_ExplicitAddAfterReadingProduct_UpdatesOnlyTheRequestSessionCart()
    {
        await using var lookup = fixture.CreateDbContext();
        var productId = await lookup.Db.Products.Where(product => product.Inventory.Sum(stock => stock.AvailableQty) > 0)
            .OrderBy(product => product.ProductId).Select(product => product.ProductId).FirstAsync(Ct);
        var fake = new ScriptedClient(
            _ => Call("get_product_details", new Dictionary<string, object?> { ["productId"] = productId }),
            _ => Call("add_to_cart", new Dictionary<string, object?> { ["productId"] = productId, ["quantity"] = 1 }),
            _ => Reply("Agregué el producto al carrito.", productId));
        await using var factory = WithClient(fake);
        using var owner = SessionClient(factory);
        using var stranger = SessionClient(factory);
        var conversation = await CreateAsync(owner);

        using var sent = await owner.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest($"Agregá {productId} al carrito", "text"), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);

        Assert.True(reply.CartChanged);
        Assert.Equal(productId, Assert.Single(reply.Cart!.Lines).Product.ProductId);
        var otherCart = await stranger.GetFromJsonAsync<CartDto>("/api/cart", Ct);
        Assert.Empty(otherCart!.Lines);
    }

    [Fact]
    public async Task SendMessage_LongInput_Returns422WithoutUsingTheModel()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var response = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(new string('a', 1001), null), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ShopApi.ReadCodeAsync(response));
    }

    [Fact]
    public async Task SendMessage_ProviderCanChangeWithinConversation_UsesSelectedClientAndRecordsTrace()
    {
        await using var factory = WithClient(
            new ScriptedClient(_ => Reply("Respuesta Gemini")),
            new ScriptedClient(messages =>
            {
                Assert.Contains(messages, message => message.Role == ChatRole.Assistant && message.Text == "Respuesta Gemini");
                return Reply("Respuesta local");
            }));
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        var path = $"/api/conversations/{conversation}/messages";
        var turns = new[] { (LlmProviders.Gemini, "Respuesta Gemini"), (LlmProviders.Ollama, "Respuesta local") };

        foreach (var (provider, expected) in turns)
        {
            using var sent = await client.PostAsJsonAsync(path, new SendMessageRequest("Tengo una consulta", "text", provider), Ct);
            var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
            var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
            Assert.False(reply.Degraded);
            Assert.Equal(expected, reply.Message);
            Assert.Equal(provider, trace!.Provider);
        }
    }

    [Fact]
    public async Task SendMessage_UnknownProvider_ReturnsValidationError()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("Tengo una consulta", "text", "unknown"), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sent.StatusCode);
        Assert.Contains("provider", await sent.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendMessage_OllamaCheapestUsbCLaptop_ReturnsCurrentCatalogResult()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("quiero una laptop con usb-c, la mas barata", "text", LlmProviders.Ollama), Ct);

        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        var item = Assert.Single(reply.Products);
        Assert.False(reply.Degraded);
        Assert.Contains("carga por USB-C", reply.Message);
        Assert.Equal("MN-LAP-0021", item.ProductId);
        Assert.Equal(560.78m, item.CurrentPrice);
        Assert.True(item.Availability.AvailableQty > 0);
        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
        Assert.Equal("catalog", trace!.Model);
        Assert.Equal("search_products", Assert.Single(trace.Steps).ToolName);
    }

    [Theory]
    [InlineData("laptops de 14 pulgadas de precio entre 800 y 1200 dolares",
        """{"search":true,"minPrice":800,"maxPrice":1200}""", false)]
    [InlineData("son muy caras, recomendame 5 laptops de 14 pulgadas que no sean atlas",
        """{"search":false}""", true)]
    public async Task SendMessage_OllamaLaptopSearch_UsesOnePlanAndAppliesCatalogFilters(string query, string json, bool excludeAtlas)
    {
        var fake = new ScriptedClient(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, json)));
        await using var factory = WithClient(new ScriptedClient(), fake);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(query, "text", LlmProviders.Ollama), Ct);

        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.False(reply.Degraded);
        Assert.NotEmpty(reply.Products);
        await using var lookup = fixture.CreateDbContext();
        var ids = reply.Products.Select(p => p.ProductId).ToArray();
        var screenMatches = await lookup.Db.ProductSpecs.CountAsync(s =>
            ids.Contains(s.ProductId) && s.AttributeName == "Screen Size" && s.ValueNumber == 14, Ct);
        Assert.Equal(ids.Length, screenMatches);
        if (excludeAtlas)
        {
            Assert.Equal(5, reply.Products.Count);
            Assert.All(reply.Products, p => Assert.NotEqual("Atlas", p.Brand));
            Assert.Equal(reply.Products.Select(p => p.CurrentPrice).Order(), reply.Products.Select(p => p.CurrentPrice));
        }
        else
        {
            Assert.All(reply.Products, p => Assert.InRange(p.CurrentPrice, 800m, 1200m));
        }

        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
        Assert.Collection(trace!.Steps, step => Assert.Equal("llm", step.Kind),
            step => Assert.Equal("search_products", step.ToolName));
    }

    [Fact]
    public async Task SendMessage_CompareUsesCatalogTable_PopulatesOneColumnPerProduct()
    {
        await using var lookup = fixture.CreateDbContext();
        var ids = await lookup.Db.Products.Where(product => product.CategoryId == "CAT03")
            .OrderBy(product => product.ProductId).Take(2).Select(product => product.ProductId).ToArrayAsync(Ct);
        var fake = new ScriptedClient(
            _ => Call("compare_products", new Dictionary<string, object?> { ["productIds"] = ids }),
            _ => Call("respond", new Dictionary<string, object?>
            {
                ["message"] = "Podés comparar estas dos opciones.", ["productIds"] = ids, ["comparison"] = true,
            }));
        await using var factory = WithClient(fake);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest($"Compará {ids[0]} con {ids[1]}", "text"), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);

        Assert.NotNull(reply.Comparison);
        Assert.Equal(ids, reply.Comparison.ProductIds);
        Assert.Contains(reply.Comparison.Rows, row => row.Attribute == "Precio (USD)");
        Assert.All(reply.Comparison.Rows, row => Assert.Equal(2, row.Values.Count));
    }

    [Fact]
    public async Task SendMessage_SessionLimitReached_RejectsAdditionalTurn()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        using var other = SessionClient(factory);
        var conversation = await CreateAsync(client);
        var otherConversation = await CreateAsync(other);
        var body = new SendMessageRequest(" ", null);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            using var invalid = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages", body, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        }

        using var limited = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages", body, Ct);
        using var independent = await other.PostAsJsonAsync($"/api/conversations/{otherConversation}/messages", body, Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(ErrorCodes.RateLimited, await ShopApi.ReadCodeAsync(limited));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, independent.StatusCode);
    }

    private WebApplicationFactory<Program> WithClient(IChatClient fake, IChatClient? local = null)
    {
        fixture.SkipIfUnavailable();
        return fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAllKeyed<IChatClient>(LlmProviders.Gemini);
            services.AddKeyedSingleton(LlmProviders.Gemini, fake);
            services.RemoveAllKeyed<IChatClient>(LlmProviders.Ollama);
            services.AddKeyedSingleton(LlmProviders.Ollama, local ?? new ScriptedClient());
        }));
    }

    private static HttpClient SessionClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Session.HeaderName, Guid.NewGuid().ToString());
        return client;
    }

    private static async Task<Guid> CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/conversations", null, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ShopApi.ReadAsync<CreateConversationResponse>(response)).ConversationId;
    }

    private static ChatResponse Reply(string text, params string[] ids) => Call("respond",
        new Dictionary<string, object?> { ["message"] = text, ["productIds"] = ids });

    private static ChatResponse Call(string name, Dictionary<string, object?> args) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString(), name, args)]));

    private sealed class ScriptedClient(params Func<IEnumerable<ChatMessage>, ChatResponse>[] responses) : IChatClient
    {
        private readonly Queue<Func<IEnumerable<ChatMessage>, ChatResponse>> _responses = new(responses);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_responses.Dequeue()(messages));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
