using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MercaNova.Api.Assistant.Tools;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Assistant;

internal sealed record AgentTurn(AssistantReply Reply, AgentRunDto Run);

internal sealed class AgentLoop(
    AgentModel model, IEnumerable<IAssistantTool> availableTools, IOptions<AgentOptions> settings, ILogger<AgentLoop> logger)
{
    private const string DegradedMessage = "El asistente no está disponible en este momento. Podés seguir usando el buscador del catálogo.";
    private readonly Dictionary<string, IAssistantTool> _tools = availableTools.ToDictionary(tool => tool.Declaration.Name);

    public async Task<AgentTurn> RunAsync(Guid conversationId, Guid sessionId, string userText,
        List<ChatMessage> messages, string provider, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.Value.TurnTimeoutSeconds));
        var token = timeout.Token;
        var trace = new AgentTrace();
        var products = new Dictionary<string, ProductSummaryDto>(StringComparer.Ordinal);
        var prices = new HashSet<decimal>();
        ComparisonDto? comparison = null;
        CartDto? changedCart = null;
        string? previousCall = null;
        var corrected = false;
        var currentModel = model.Primary(provider);
        IList<AITool> declarations = [.. _tools.Values.Select(tool => tool.Declaration), AgentOutput.Declaration];
        messages.Add(new ChatMessage(ChatRole.User, userText));

        try
        {
            if (provider == LlmProviders.Ollama && LaptopSearchPlan.RequestedSize(userText) is { } size &&
                _tools.TryGetValue(SearchProductsTool.Name, out var laptopSearch))
            {
                var attempt = await model.CallAsync(
                    [new ChatMessage(ChatRole.System, LaptopSearchPlan.Instructions), new ChatMessage(ChatRole.User, userText)],
                    [], trace, provider, currentModel, false, token, LaptopSearchPlan.Format);
                currentModel = attempt.Model;
                if (attempt.Response is null)
                {
                    return Finish(attempt.StopReason);
                }

                // Los filtros expresados sin ambigüedad tienen prioridad sobre el JSON del modelo.
                var plan = LaptopSearchPlan.ExplicitFilters(userText) ??
                    ToolArguments.ReadJson<LaptopSearchPlan>(attempt.Response.Text);
                if (plan?.Search == true)
                {
                    var started = Stopwatch.GetTimestamp();
                    var result = await laptopSearch.ExecuteAsync(plan.SearchArguments(size),
                        new ToolContext(sessionId, userText, products, false, provider), token);
                    trace.Record("tool", SearchProductsTool.Name, result.Summary, result.TraceArgs,
                        AgentTrace.ElapsedSince(started), result.Error);
                    if (result.Error is null)
                    {
                        foreach (var product in result.Products)
                        {
                            products.Add(product.ProductId, product);
                        }

                        var message = result.Products.Count == 0
                            ? "No encontré notebooks en stock que coincidan con esos filtros."
                            : "Encontré estas notebooks en stock que coinciden con tu búsqueda.";
                        return Finish(AgentStop.FinalAnswer, new AgentOutput(message,
                            result.Products.Select(product => product.ProductId).ToList(), null, null), true);
                    }
                }
                else if (plan?.Search is null)
                {
                    RecordGuardrail("invalid_search_plan");
                }
            }

            if (provider == LlmProviders.Ollama &&
                SearchProductsTool.CheapestUsbCLaptop(userText) is { } filters &&
                _tools.TryGetValue(SearchProductsTool.Name, out var exactSearch))
            {
                var started = Stopwatch.GetTimestamp();
                var result = await exactSearch.ExecuteAsync(filters, new ToolContext(sessionId, userText, products, false, provider), token);
                trace.Record("tool", SearchProductsTool.Name, result.Summary, result.TraceArgs, AgentTrace.ElapsedSince(started), result.Error);
                if (result.Error is null)
                {
                    currentModel = "catalog";
                    var product = result.Products.SingleOrDefault();
                    if (product is null)
                    {
                        return Finish(AgentStop.FinalAnswer, new AgentOutput(
                            "No encontré notebooks en stock con carga por USB-C confirmada en el catálogo.", [], null, null), true);
                    }

                    products.Add(product.ProductId, product);
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(
                        $"La notebook en stock más barata con carga por USB-C confirmada es la {product.Name}.",
                        [product.ProductId], null, null), true);
                }
            }

            while (trace.ModelCalls < settings.Value.MaxSteps)
            {
                var attempt = await model.CallAsync(messages, declarations, trace, provider, currentModel, corrected, token);
                currentModel = attempt.Model;
                if (attempt.Response is not { } response)
                {
                    return Finish(attempt.StopReason);
                }

                messages.AddRange(response.Messages);
                var calls = response.Messages.SelectMany(message => message.Contents.OfType<FunctionCallContent>()).ToArray();
                var final = calls is [{ Name: AgentOutput.Name } structured] ? structured : null;
                if (attempt.JsonReply || final is not null)
                {
                    var output = attempt.JsonReply
                        ? ToolArguments.ReadJson<AgentOutput>(response.Text)
                        : ToolArguments.Read<AgentOutput>(final!.Arguments);
                    if (output?.IsGrounded(products, prices, comparison) == true)
                    {
                        return Finish(AgentStop.FinalAnswer, output, true);
                    }

                    RecordGuardrail("invalid_output", output?.HasValidShape == true ? "ungrounded" : "invalid_schema");
                    if (corrected || trace.ModelCalls >= settings.Value.MaxSteps)
                    {
                        return Finish(AgentStop.InvalidOutput, output);
                    }

                    corrected = true;
                    if (final is not null)
                    {
                        ReturnToolResult(final, new
                        {
                            error = "Respond again. Set productIds to verified IDs or an empty array. Omit all monetary amounts, including the user's budget, and any unsupported claims.",
                        });
                    }
                    continue;
                }

                if (calls.Length == 0)
                {
                    RecordGuardrail("missing_structured_output");
                    if (corrected)
                    {
                        return Finish(AgentStop.InvalidOutput);
                    }

                    corrected = true;
                    messages.Add(new ChatMessage(ChatRole.User,
                        "Use the respond function for the final answer. Set productIds to verified IDs or an empty array."));
                    continue;
                }

                if (trace.ModelCalls >= settings.Value.MaxSteps)
                {
                    return Finish(AgentStop.MaxSteps);
                }

                if (corrected)
                {
                    RecordGuardrail("missing_structured_output");
                    return Finish(AgentStop.InvalidOutput);
                }

                foreach (var call in calls)
                {
                    var signature = call.Name + ":" + Canonical(JsonSerializer.SerializeToElement(call.Arguments));
                    if (signature == previousCall)
                    {
                        trace.Record("tool", _tools.ContainsKey(call.Name) ? call.Name : null, error: "repeated_tool_call");
                        return Finish(AgentStop.RepeatedTool);
                    }

                    previousCall = signature;
                    var started = Stopwatch.GetTimestamp();
                    var known = _tools.TryGetValue(call.Name, out var tool);
                    var result = known
                        ? await tool!.ExecuteAsync(call.Arguments, new ToolContext(sessionId, userText, products, changedCart is not null, provider), token)
                        : ToolResult.Rejected("Use a declared tool. Call respond on its own at the end of the turn.");
                    trace.Record("tool", known ? call.Name : null, result.Summary, result.TraceArgs,
                        AgentTrace.ElapsedSince(started), result.Error);
                    foreach (var product in result.Products)
                    {
                        products[product.ProductId] = product;
                        prices.Add(product.CurrentPrice);
                    }

                    comparison = result.Comparison ?? comparison;
                    changedCart = result.Cart ?? changedCart;
                    ReturnToolResult(call, result.Payload);
                }
            }

            return Finish(AgentStop.MaxSteps);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return Finish(AgentStop.Timeout);
        }
        catch (Exception exception)
        {
            trace.Record("guardrail", error: "turn_error");
            logger.LogWarning("Agent run {RunId} failed: {FailureType}", trace.RunId, exception.GetType().Name);
            return Finish(AgentStop.Error);
        }

        void ReturnToolResult(FunctionCallContent call, object value) =>
            messages.Add(new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent(call.CallId, JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web))]));

        void RecordGuardrail(string reason, string? detail = null)
        {
            trace.Record("guardrail", summary: detail, error: reason);
            logger.LogWarning("Agent run {RunId} rejected output from {Provider}/{Model}: {Reason} ({Detail})",
                trace.RunId, provider, currentModel, reason, detail);
        }

        AgentTurn Finish(string reason, AgentOutput? output = null, bool grounded = false)
        {
            var completed = reason == AgentStop.FinalAnswer;
            var selected = output?.SelectProducts(products) ?? [];
            var text = grounded ? output!.Message!.Trim()
                : reason == AgentStop.InvalidOutput
                    ? selected.Count > 0
                        ? "Te muestro los productos que pude verificar. Probá precisar tu consulta para obtener una recomendación."
                        : "No pude verificar una respuesta para esta consulta. Probá reformularla o usar el buscador del catálogo."
                    : DegradedMessage;
            if (changedCart is not null && !grounded)
            {
                text = $"El carrito se actualizó. {text}";
            }

            var table = grounded && output!.Comparison == true ? comparison : null;
            if (table is not null)
            {
                selected = selected.Concat(table.ProductIds.Select(id => products[id])).DistinctBy(product => product.ProductId).ToArray();
            }

            var reply = new AssistantReply(trace.RunId, text, selected,
                !completed, grounded ? output!.ClarificationQuestion : null, table, changedCart is not null, changedCart);
            var status = completed ? "completed" : reason == AgentStop.Error ? "failed" : "degraded";
            var run = new AgentRunDto(trace.RunId, conversationId, provider, trace.LastModel ?? currentModel, status, reason,
                trace.InputTokens, trace.OutputTokens, trace.ElapsedMs, trace.Steps);
            logger.LogInformation("Agent run {RunId} used {Provider}/{Model} and finished {Status} with {StopReason}: {Steps} steps, {InputTokens} input and {OutputTokens} output tokens in {ElapsedMs} ms",
                run.RunId, run.Provider, run.Model, run.Status, run.StopReason, run.Steps.Count, run.InputTokens, run.OutputTokens, run.LatencyMs);
            return new AgentTurn(reply, run);
        }
    }

    private static string Canonical(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => JsonSerializer.Serialize(property.Name) + ":" + Canonical(property.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]",
        JsonValueKind.Number when value.TryGetDecimal(out var number) => number.ToString("G29", CultureInfo.InvariantCulture),
        _ => value.GetRawText(),
    };
}
