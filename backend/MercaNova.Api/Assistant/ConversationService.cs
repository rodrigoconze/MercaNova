using System.Text.Json;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using MercaNova.Api.Configuration;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Npgsql;

namespace MercaNova.Api.Assistant;

internal sealed class ConversationService(
    MercaNovaDbContext db, NpgsqlDataSource dataSource, CartService cart,
    CatalogService catalog, AgentLoop agent, IOptions<AgentOptions> options, IOptions<LlmOptions> llm, TimeProvider time)
{
    private const int MaxMessageLength = 1000;

    public async Task<CreateConversationResponse> CreateAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var conversation = new Conversation(Guid.NewGuid(), sessionId, time.GetUtcNow().UtcDateTime);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(cancellationToken);
        return new CreateConversationResponse(conversation.ConversationId, conversation.CreatedAt);
    }

    public async Task<ServiceResult<IReadOnlyList<ChatMessageDto>>> ReadAsync(
        Guid conversationId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (!await OwnsConversationAsync(conversationId, sessionId, cancellationToken))
        {
            return ConversationNotFound();
        }

        var rows = await db.ConversationMessages.AsNoTracking().Where(row => row.ConversationId == conversationId)
            .OrderBy(row => row.CreatedAt).ThenByDescending(row => row.Role).ThenBy(row => row.MessageId)
            .ToListAsync(cancellationToken);
        var dialogue = rows.Select(row => (Row: row, Reply: ReadReply(row))).ToArray();
        var current = await LoadCurrentProductsAsync(dialogue.SelectMany(entry => entry.Reply?.Products ?? []), cancellationToken);
        return dialogue.Select(entry => new ChatMessageDto(entry.Row.MessageId, entry.Row.Role, entry.Row.CreatedAt,
            entry.Row.Text, entry.Row.InputMode, entry.Reply is null ? null : RefreshProducts(entry.Reply, current))).ToArray();
    }

    public async Task<ServiceResult<AssistantReply>> SendAsync(Guid conversationId, Guid sessionId,
        SendMessageRequest request, CancellationToken cancellationToken)
    {
        var mode = request.InputMode ?? "text";
        var provider = request.Provider ?? llm.Value.Provider;
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > MaxMessageLength)
        {
            errors["text"] = ["Escribí un mensaje de entre 1 y 1.000 caracteres."];
        }

        if (mode is not ("text" or "voice"))
        {
            errors["inputMode"] = ["El modo de entrada debe ser text o voice."];
        }

        if (provider is not (LlmProviders.Gemini or LlmProviders.Ollama))
        {
            errors["provider"] = ["Elegí Gemini u Ollama como proveedor del chat."];
        }

        if (errors.Count != 0)
        {
            return ServiceError.Validation(errors);
        }

        if (!await OwnsConversationAsync(conversationId, sessionId, cancellationToken))
        {
            return ConversationNotFound();
        }

        // Una conexión aparte sostiene el lock del turno. CartService puede abrir su propia transacción.
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended(@conversation, 0))",
            connection, transaction);
        command.Parameters.AddWithValue("conversation", $"assistant:{conversationId:D}");
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
        {
            return new ServiceError(StatusCodes.Status429TooManyRequests, ErrorCodes.RateLimited,
                "Ya hay una respuesta en curso", "Esperá que termine antes de enviar otro mensaje.");
        }

        var previous = await db.ConversationMessages.AsNoTracking().Where(row => row.ConversationId == conversationId)
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Role).ThenByDescending(row => row.MessageId)
            .Take(options.Value.HistoryMessages).ToListAsync(cancellationToken);
        previous.Reverse();
        var dialogue = previous.Select(row => (Row: row, Reply: ReadReply(row))).ToArray();
        var references = dialogue.Where(entry => entry.Reply is not null).SelectMany(entry => entry.Reply!.Products)
            .Select(product => new ProductReference(product.ProductId, product.Name)).DistinctBy(product => product.ProductId);
        var currentCart = await cart.GetCartAsync(sessionId, cancellationToken);
        List<ChatMessage> context = [new ChatMessage(ChatRole.System, AgentPrompt.Create(currentCart, references))];
        foreach (var entry in dialogue)
        {
            context.Add(entry.Row.Role == "user"
                ? new ChatMessage(ChatRole.User, entry.Row.Text)
                : new ChatMessage(ChatRole.Assistant, string.Join(" ", new[] { entry.Reply?.Message, entry.Reply?.ClarificationQuestion }
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct())));
        }

        var text = request.Text!.Trim();
        var startedAt = time.GetUtcNow().UtcDateTime;
        var turn = await agent.RunAsync(conversationId, sessionId, text, context, provider, cancellationToken);

        // Una desconexión del cliente no borra la traza de un turno que ya se ejecutó.
        using var saveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var current = await LoadCurrentProductsAsync(turn.Reply.Products, saveTimeout.Token);
        var reply = RefreshProducts(turn.Reply, current);
        var run = turn.Run;
        db.ConversationMessages.AddRange(
            new ConversationMessage(Guid.NewGuid(), conversationId, "user", startedAt, text, mode, null),
            new ConversationMessage(Guid.NewGuid(), conversationId, "assistant", time.GetUtcNow().UtcDateTime,
                null, null, JsonSerializer.Serialize(reply, JsonSerializerOptions.Web)));
        db.AgentRuns.Add(new AgentRun(run.RunId, conversationId, run.Provider, run.Model, run.Status,
            run.StopReason, run.InputTokens, run.OutputTokens, run.LatencyMs, startedAt));
        db.AgentSteps.AddRange(run.Steps.Select(step => new AgentStep(run.RunId, step.StepNo, step.Kind,
            step.ToolName, step.Args?.GetRawText(), step.ResultSummary, step.LatencyMs, step.Error)));
        await db.SaveChangesAsync(saveTimeout.Token);
        return reply;
    }

    public async Task<ServiceResult<AgentRunDto>> ReadRunAsync(Guid runId, Guid sessionId, CancellationToken cancellationToken)
    {
        var run = await db.AgentRuns.AsNoTracking().SingleOrDefaultAsync(row => row.RunId == runId &&
            db.Conversations.Any(conversation => conversation.ConversationId == row.ConversationId &&
                conversation.SessionId == sessionId), cancellationToken);
        if (run is null)
        {
            return ServiceError.NotFound(ErrorCodes.AgentRunNotFound, "Ejecución no encontrada");
        }

        var steps = await db.AgentSteps.AsNoTracking().Where(row => row.RunId == runId).OrderBy(row => row.StepNo)
            .ToListAsync(cancellationToken);
        return new AgentRunDto(run.RunId, run.ConversationId, run.Provider, run.Model, run.Status,
            run.StopReason, run.InputTokens, run.OutputTokens, run.LatencyMs,
            steps.Select(step => new AgentStepDto(step.StepNo, step.Kind, step.ToolName,
                step.Args is null ? null : JsonSerializer.Deserialize<JsonElement>(step.Args),
                step.ResultSummary, step.LatencyMs, step.Error)).ToArray());
    }

    private async Task<Dictionary<string, ProductSummaryDto>> LoadCurrentProductsAsync(
        IEnumerable<ProductSummaryDto> snapshots, CancellationToken cancellationToken)
    {
        var ids = snapshots.Select(product => product.ProductId).Distinct().ToArray();
        var products = await catalog.LoadSummariesAsync(ids, cancellationToken);
        return products.ToDictionary(product => product.ProductId);
    }

    private static AssistantReply RefreshProducts(AssistantReply reply, IReadOnlyDictionary<string, ProductSummaryDto> currentById)
    {
        var current = reply.Products.Where(product => currentById.ContainsKey(product.ProductId))
            .Select(product => currentById[product.ProductId]).ToArray();
        var changed = current.Length != reply.Products.Count || current.Zip(reply.Products).Any(pair =>
            pair.First.CurrentPrice != pair.Second.CurrentPrice || pair.First.Availability != pair.Second.Availability);
        return changed
            ? reply with
            {
                Products = current, Comparison = null, ClarificationQuestion = null,
                Message = reply.CartChanged
                    ? "El carrito se actualizó. Te muestro la información actual del catálogo."
                    : "La información del catálogo cambió durante la consulta. Te muestro los datos actuales.",
            }
            : reply with { Products = current };
    }

    private Task<bool> OwnsConversationAsync(Guid conversationId, Guid sessionId, CancellationToken cancellationToken) =>
        db.Conversations.AnyAsync(row => row.ConversationId == conversationId && row.SessionId == sessionId, cancellationToken);

    private static AssistantReply? ReadReply(ConversationMessage message) =>
        message.Reply is null ? null : JsonSerializer.Deserialize<AssistantReply>(message.Reply, JsonSerializerOptions.Web);

    private static ServiceError ConversationNotFound() =>
        ServiceError.NotFound(ErrorCodes.ConversationNotFound, "Conversación no encontrada");
}
