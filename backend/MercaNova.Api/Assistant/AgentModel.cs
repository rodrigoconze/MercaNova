using System.Diagnostics;
using System.Net;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Assistant;

internal sealed class AgentModel(
    IServiceProvider services,
    IOptions<LlmOptions> llm,
    IOptions<GeminiOptions> gemini,
    IOptions<OllamaOptions> ollama,
    IOptions<AgentOptions> agent,
    ILogger<AgentModel> logger)
{
    internal static ChatResponseFormat OllamaReplyFormat { get; } =
        ChatResponseFormat.ForJsonSchema(AgentOutput.Declaration.JsonSchema, AgentOutput.Name);

    public string Primary(string provider) => provider == LlmProviders.Ollama ? ollama.Value.ChatModel : gemini.Value.ChatModel;

    public async Task<(ChatResponse? Response, string Model, string StopReason, bool JsonReply)> CallAsync(
        List<ChatMessage> messages, IList<AITool> tools, AgentTrace trace, string provider, string model, bool requireReply,
        CancellationToken cancellationToken, ChatResponseFormat? searchFormat = null)
    {
        var retries = 0;
        var fallback = provider == LlmProviders.Ollama ? ollama.Value.FallbackChatModel : gemini.Value.FallbackChatModel;
        while (trace.ModelCalls < agent.Value.MaxSteps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            trace.ModelCalls++;
            trace.LastModel = model;
            var started = Stopwatch.GetTimestamp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(llm.Value.TimeoutSeconds));
            try
            {
                var client = services.GetRequiredKeyedService<IChatClient>(provider);
                var replyOnly = requireReply || trace.ModelCalls == agent.Value.MaxSteps;
                var jsonReply = provider == LlmProviders.Ollama && replyOnly;
                var options = new ChatOptions
                {
                    ModelId = model,
                    Temperature = jsonReply || searchFormat is not null ? 0 : (float)llm.Value.Temperature,
                    Tools = jsonReply || searchFormat is not null ? null : replyOnly ? [AgentOutput.Declaration] : tools,
                    ToolMode = replyOnly && !jsonReply && searchFormat is null ? ChatToolMode.RequireAny : null,
                    ResponseFormat = searchFormat ?? (jsonReply ? OllamaReplyFormat : null),
                };
                var input = jsonReply && searchFormat is null
                    ? (IEnumerable<ChatMessage>)[.. messages, new ChatMessage(ChatRole.User,
                        "Cerrá el turno en español con el objeto JSON indicado por el esquema. Usá solo datos verificados. Si no hay productos verificados, productIds debe ser un arreglo vacío.")]
                    : messages;
                var response = await client.GetResponseAsync(input, options, timeout.Token);
                trace.AddUsage(response.Usage);
                trace.Record("llm", summary: model,
                    args: new { outputFormat = searchFormat is not null ? "search_plan" : jsonReply ? "json_schema" : "tool_call" },
                    latencyMs: AgentTrace.ElapsedSince(started));
                return (response, model, AgentStop.FinalAnswer, jsonReply);
            }
            catch (Exception exception)
            {
                var reason = Classify(exception);
                trace.Record("llm", summary: model, latencyMs: AgentTrace.ElapsedSince(started), error: reason ?? "model_error");
                cancellationToken.ThrowIfCancellationRequested();
                if (reason is null)
                {
                    return (null, model, AgentStop.Error, false);
                }

                if (trace.ModelCalls >= agent.Value.MaxSteps)
                {
                    break;
                }

                if (retries < llm.Value.MaxRetries)
                {
                    retries++;
                    trace.Record("retry", summary: model, error: reason);
                    logger.LogWarning("Retrying agent run {RunId} model {Model}, attempt {Attempt}: {Reason}",
                        trace.RunId, model, retries, reason);
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * (1 << (retries - 1))), cancellationToken);
                }
                else if (model == Primary(provider) && !string.IsNullOrWhiteSpace(fallback) && fallback != model)
                {
                    model = fallback;
                    trace.Record("fallback", summary: fallback, error: reason);
                    logger.LogWarning("Agent run {RunId} using fallback {Model}: {Reason}", trace.RunId, model, reason);
                }
                else
                {
                    return (null, model, reason == "timeout" ? AgentStop.Timeout : AgentStop.Error, false);
                }
            }
        }

        return (null, model, AgentStop.MaxSteps, false);
    }

    private static string? Classify(Exception exception) => exception switch
    {
        OperationCanceledException or TimeoutException => "timeout",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "rate_limited",
        HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError and <= (HttpStatusCode)599 } => "provider_error",
        _ => null,
    };
}

internal static class AgentStop
{
    public const string FinalAnswer = "final_answer";
    public const string MaxSteps = "max_steps";
    public const string RepeatedTool = "repeated_tool_call";
    public const string Timeout = "timeout";
    public const string Error = "unrecoverable_error";
    public const string InvalidOutput = "invalid_output";
}
