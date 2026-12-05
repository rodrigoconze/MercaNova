using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MercaNova.Api.Assistant;

public sealed record CreateConversationResponse(Guid ConversationId, DateTime CreatedAt);
public sealed record SendMessageRequest(string? Text, string? InputMode, string? Provider = null);
public sealed record ChatMessageDto(Guid MessageId, string Role, DateTime CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InputMode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AssistantReply? Reply);
public sealed record ComparisonDto(IReadOnlyList<string> ProductIds, IReadOnlyList<ComparisonRow> Rows);
public sealed record ComparisonRow(string Attribute, IReadOnlyList<string?> Values);

public sealed record AssistantReply(
    Guid RunId,
    string Message,
    IReadOnlyList<ProductSummaryDto> Products,
    bool Degraded,
    string? ClarificationQuestion = null,
    ComparisonDto? Comparison = null,
    bool CartChanged = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CartDto? Cart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NextAction = null);

public sealed record AgentRunDto(Guid RunId, Guid ConversationId, string Provider, string Model,
    string Status, string StopReason, long InputTokens, long OutputTokens, long LatencyMs, IReadOnlyList<AgentStepDto> Steps);

public sealed record AgentStepDto(int StepNo, string Kind, string? ToolName, JsonElement? Args,
    string? ResultSummary, long LatencyMs, string? Error);
