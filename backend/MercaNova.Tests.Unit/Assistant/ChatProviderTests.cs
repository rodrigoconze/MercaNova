using System.Net;
using System.Text;
using System.Text.Json;
using Google.GenAI;
using Google.GenAI.Types;
using MercaNova.Api.Assistant;
using MercaNova.Api.Search;
using Microsoft.Extensions.AI;
using OllamaSharp;

namespace MercaNova.Tests.Unit.Assistant;

public class ChatProviderTests
{
    [Fact]
    public async Task Ollama_DeclaredFinalTool_SendsSchemaAndReturnsCallWithoutExecuting()
    {
        using var handler = new CaptureHandler(HttpStatusCode.OK, """
            {"model":"llama3.1","done":true,"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"respond","arguments":{"message":"¿Qué buscás?","productIds":[]}}}]}}
            """);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        using IChatClient client = new OllamaApiClient(http, "llama3.1");

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hola")],
            new ChatOptions { Tools = [AgentOutput.Declaration] }, TestContext.Current.CancellationToken);

        Assert.Equal("respond", Assert.Single(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()).Name);
        using var body = JsonDocument.Parse(handler.RequestBody!);
        var tool = body.RootElement.GetProperty("tools")[0].GetProperty("function");
        Assert.Equal("respond", tool.GetProperty("name").GetString());
        Assert.Contains("productIds", tool.GetProperty("parameters").GetProperty("properties").EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task Ollama_StructuredReply_SendsNativeJsonSchema()
    {
        using var handler = new CaptureHandler(HttpStatusCode.OK, """
            {"model":"llama3.1","done":true,"message":{"role":"assistant","content":"{\"message\":\"Hola\",\"productIds\":[]}"}}
            """);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        using IChatClient client = new OllamaApiClient(http, "llama3.1");

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hola")],
            new ChatOptions { ResponseFormat = AgentModel.OllamaReplyFormat }, TestContext.Current.CancellationToken);

        using var request = JsonDocument.Parse(handler.RequestBody!);
        var format = request.RootElement.GetProperty("format");
        Assert.Equal("object", format.GetProperty("type").GetString());
        Assert.Contains(format.GetProperty("required").EnumerateArray(), field => field.GetString() == "productIds");
        Assert.Contains("Hola", response.Text);
    }

    [Fact]
    public async Task Gemini_RateLimit_NormalizesStatusAfterOneRequest()
    {
        using var handler = new CaptureHandler(HttpStatusCode.TooManyRequests, """
            {"error":{"code":429,"message":"Quota exceeded","status":"RESOURCE_EXHAUSTED"}}
            """);
        using var http = new HttpClient(handler);
        await using var native = new Client(apiKey: "synthetic-test-key", clientOptions: new ClientOptions { HttpClientFactory = () => http });
        using IChatClient client = new GeminiAgentClient(native.AsIChatClient("test-model"));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "Hola")], new ChatOptions { Tools = [AgentOutput.Declaration] },
            TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Equal(1, handler.Calls);
        Assert.Contains("\"respond\"", handler.RequestBody);
    }

    private sealed class CaptureHandler(HttpStatusCode status, string responseBody) : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }
}
