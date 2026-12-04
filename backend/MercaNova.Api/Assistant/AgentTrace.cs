using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant;

internal sealed class AgentTrace
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly List<AgentStepDto> _steps = [];
    public Guid RunId { get; } = Guid.NewGuid();
    public int ModelCalls { get; set; }
    public string? LastModel { get; set; }
    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }
    public long ElapsedMs => ElapsedSince(_started);
    public IReadOnlyList<AgentStepDto> Steps => _steps;

    public void Record(string kind, string? name = null, string? summary = null, object? args = null,
        long latencyMs = 0, string? error = null) =>
        _steps.Add(new AgentStepDto(_steps.Count + 1, kind, name,
            args is null ? null : JsonSerializer.SerializeToElement(args, JsonSerializerOptions.Web),
            summary, latencyMs, error));

    public void AddUsage(UsageDetails? usage)
    {
        InputTokens += usage?.InputTokenCount ?? 0;
        OutputTokens += usage?.OutputTokenCount ?? 0;
    }

    public static long ElapsedSince(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
