using System.Net;
using MercaNova.Api.Assistant;
using MercaNova.Api.Assistant.Tools;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MercaNova.Tests.Unit.Assistant;

public class AgentLoopTests
{
    [Fact]
    public async Task RunAsync_RepeatedToolArguments_IgnoresObjectPropertyOrderAndStops()
    {
        var fake = new FakeChatClient(
            Call(SearchProductsTool.Name, new Dictionary<string, object?> { ["query"] = "mouse", ["limit"] = 2 }),
            Call(SearchProductsTool.Name, new Dictionary<string, object?> { ["limit"] = 2, ["query"] = "mouse" }));
        var tool = new SearchStub();

        var result = await RunAsync(fake, tools: [tool]);

        Assert.Equal(AgentStop.RepeatedTool, result.Run.StopReason);
        Assert.Equal(1, tool.Executions);
        Assert.True(result.Reply.Degraded);
    }

    [Fact]
    public async Task RunAsync_ModelCallsExhausted_StopsAtConfiguredMaximum()
    {
        var fake = new FakeChatClient(Call(SearchProductsTool.Name, new Dictionary<string, object?> { ["query"] = "mouse" }));
        var tool = new SearchStub();

        var result = await RunAsync(fake, maxSteps: 1, tools: [tool]);

        Assert.Equal(AgentStop.MaxSteps, result.Run.StopReason);
        Assert.Single(fake.Models);
        Assert.Equal(0, tool.Executions);
    }

    [Fact]
    public async Task RunAsync_LastAvailableCall_OffersOnlyStructuredReply()
    {
        const string reply = "No encontré coincidencias. ¿Podés flexibilizar el presupuesto?";
        var fake = new FakeChatClient(
            Call(SearchProductsTool.Name, new Dictionary<string, object?> { ["query"] = "laptop" }),
            Final(reply));
        var tool = new SearchStub();

        var result = await RunAsync(fake, maxSteps: 2, tools: [tool]);

        Assert.Contains(SearchProductsTool.Name, fake.OfferedTools[0]);
        Assert.Equal(AgentOutput.Name, Assert.Single(fake.OfferedTools[1]));
        Assert.Equal(1, tool.Executions);
        Assert.Equal(AgentStop.FinalAnswer, result.Run.StopReason);
        Assert.Equal(reply, result.Reply.Message);
        Assert.False(result.Reply.Degraded);
    }

    [Fact]
    public async Task RunAsync_TransientErrors_RetriesBeforeSwitchingToTheFallback()
    {
        var unavailable = new HttpRequestException("Simulated 503", null, HttpStatusCode.ServiceUnavailable);
        var fake = new FakeChatClient(() => throw unavailable, () => throw unavailable, Final("¿Qué tipo de producto buscás?"));

        var result = await RunAsync(fake, retries: 1);

        Assert.Equal(new[] { "primary", "primary", "fallback" }, fake.Models);
        Assert.Equal(AgentStop.FinalAnswer, result.Run.StopReason);
        Assert.Contains(result.Run.Steps, step => step.Kind == "retry");
        Assert.Contains(result.Run.Steps, step => step.Kind == "fallback");
    }

    [Fact]
    public async Task RunAsync_NonRecoverableError_DoesNotRetry()
    {
        var fake = new FakeChatClient(() => throw new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));

        var result = await RunAsync(fake, retries: 2);

        Assert.Equal(AgentStop.Error, result.Run.StopReason);
        Assert.Single(fake.Models);
    }

    [Fact]
    public async Task RunAsync_AttemptTimesOutWithoutFallback_PreservesStopReason()
    {
        var fake = new FakeChatClient(() => throw new TimeoutException());

        var result = await RunAsync(fake, fallback: null);

        Assert.Equal(AgentStop.Timeout, result.Run.StopReason);
        Assert.Equal("timeout", Assert.Single(result.Run.Steps).Error);
    }

    [Fact]
    public async Task RunAsync_InventedPricesAndIdsOnTwoAttempts_ReplacesUnsupportedClaims()
    {
        var fake = new FakeChatClient(Final("Vale USD 99,99.", "MN-HDP-9999"), Final("Vale 250 USD.", "MN-HDP-9999"));

        var result = await RunAsync(fake);

        Assert.Equal(2, fake.Models.Count);
        Assert.Equal(AgentOutput.Name, Assert.Single(fake.OfferedTools[1]));
        Assert.Empty(result.Reply.Products);
        Assert.DoesNotContain("250", result.Reply.Message);
        Assert.Equal(2, result.Run.Steps.Count(step => step.Kind == "guardrail"));
        Assert.Equal(AgentStop.InvalidOutput, result.Run.StopReason);
        Assert.Equal("degraded", result.Run.Status);
        Assert.True(result.Reply.Degraded);
    }

    [Fact]
    public async Task RunAsync_OllamaCorrection_UsesNativeJsonAndValidatesTheReply()
    {
        var fake = new FakeChatClient(
            Final("Vale USD 99,99.", "MN-HDP-9999"),
            () => new ChatResponse(new ChatMessage(ChatRole.Assistant,
                """{"message":"¿Qué producto buscás?","productIds":[]}""")));

        var result = await RunAsync(fake, provider: LlmProviders.Ollama);

        Assert.Same(AgentModel.OllamaReplyFormat, fake.Formats[1]);
        Assert.Empty(fake.OfferedTools[1]);
        Assert.Equal(AgentStop.FinalAnswer, result.Run.StopReason);
        Assert.Equal("¿Qué producto buscás?", result.Reply.Message);
    }

    [Theory]
    [InlineData("Cuesta USD -10")]
    [InlineData("Cuesta U$S 10")]
    [InlineData("Cuesta 1 234,50 USD")]
    public void IsGrounded_UnsupportedCurrencyAmount_RejectsText(string message)
    {
        var output = new AgentOutput(message, [], null, null);

        Assert.False(output.IsGrounded(new Dictionary<string, MercaNova.Api.Catalog.ProductSummaryDto>(),
            new HashSet<decimal>(), null));
    }

    [Theory]
    [InlineData("Agregá el segundo", true)]
    [InlineData("Quiero agregar el segundo al carrito", true)]
    [InlineData("¿Podés agregar ese al carrito?", true)]
    [InlineData("Agregá ese", true)]
    [InlineData("Añadí dos auriculares al carrito", true)]
    [InlineData("Agregá ese al carrito, pero no lo compres", true)]
    [InlineData("Agregá ese al carrito, no lo agregues", false)]
    [InlineData("No agregues ese al carrito", false)]
    [InlineData("¿Cuánto sale si lo agrego al carrito?", false)]
    [InlineData("Agregá una explicación", false)]
    [InlineData("quiero agregar una unidad mas de Aether Studio 16 32/2048", true)]
    public void IsExplicitRequest_OnlyAcceptsDirectAddCommands(string text, bool expected) =>
        Assert.Equal(expected, AddToCartTool.IsExplicitRequest(text));

    [Theory]
    [InlineData("quiero una unidad de Aether", "set")]
    [InlineData("quitá una unidad del Aether", "decrease")]
    public void ParseCartEdit_UnderstandsSingularUnit(string text, string operation)
    {
        var request = Assert.IsType<CartEditRequest>(CartEditRequest.Read(text));
        Assert.Equal(operation, request.Operation);
        Assert.Equal(1, request.Quantity);
        Assert.Equal("Aether", request.Name);
    }

    private static Func<ChatResponse> Final(string text, params string[] ids) =>
        Call(AgentOutput.Name, new Dictionary<string, object?> { ["message"] = text, ["productIds"] = ids });

    private static Func<ChatResponse> Call(string name, Dictionary<string, object?> args) =>
        () => new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString(), name, args)]));

    private static async Task<AgentTurn> RunAsync(FakeChatClient fake, int maxSteps = 6, int retries = 0,
        IAssistantTool[]? tools = null, string? fallback = "fallback", string provider = LlmProviders.Gemini)
    {
        await using var services = new ServiceCollection().AddKeyedSingleton<IChatClient>(provider, fake).BuildServiceProvider();
        var agent = Options.Create(new AgentOptions { MaxSteps = maxSteps });
        var model = new AgentModel(services, Options.Create(new LlmOptions { MaxRetries = retries }),
            Options.Create(new GeminiOptions { ChatModel = "primary", FallbackChatModel = fallback }),
            Options.Create(new OllamaOptions()), agent, NullLogger<AgentModel>.Instance);
        var loop = new AgentLoop(model, tools ?? [], agent, NullLogger<AgentLoop>.Instance);
        return await loop.RunAsync(Guid.NewGuid(), Guid.NewGuid(), "Busco algo", [], provider, TestContext.Current.CancellationToken);
    }

    private sealed class FakeChatClient(params Func<ChatResponse>[] responses) : IChatClient
    {
        private readonly Queue<Func<ChatResponse>> _responses = new(responses);
        public List<string?> Models { get; } = [];
        public List<string[]> OfferedTools { get; } = [];
        public List<ChatResponseFormat?> Formats { get; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Models.Add(options?.ModelId);
            OfferedTools.Add(options?.Tools?.OfType<AIFunctionDeclaration>().Select(tool => tool.Name).ToArray() ?? []);
            Formats.Add(options?.ResponseFormat);
            return Task.FromResult(_responses.Dequeue()());
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class SearchStub : IAssistantTool
    {
        public int Executions { get; private set; }
        public AIFunctionDeclaration Declaration { get; } = ToolArguments.Declare(SearchProductsTool.Name,
            "Find products.", """{"type":"object"}""");
        public Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context,
            CancellationToken cancellationToken)
        {
            Executions++;
            return Task.FromResult(new ToolResult(new { }, [], "No matches"));
        }
    }
}
