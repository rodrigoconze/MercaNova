using System.ComponentModel.DataAnnotations;

namespace MercaNova.Api.Assistant;

internal sealed class AgentOptions
{
    [Range(1, int.MaxValue)]
    public int MaxSteps { get; set; } = 6;

    [Range(1, int.MaxValue)]
    public int TurnTimeoutSeconds { get; set; } = 45;

    [Range(0, int.MaxValue)]
    public int HistoryMessages { get; set; } = 12;
}
