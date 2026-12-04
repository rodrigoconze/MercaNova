using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MercaNova.Api.Assistant;

internal sealed record Conversation(Guid ConversationId, Guid SessionId, DateTime CreatedAt);
internal sealed record ConversationMessage(Guid MessageId, Guid ConversationId, string Role, DateTime CreatedAt,
    string? Text, string? InputMode, string? Reply);
internal sealed record AgentRun(Guid RunId, Guid ConversationId, string Provider, string Model, string Status,
    string StopReason, long InputTokens, long OutputTokens, long LatencyMs, DateTime CreatedAt);
internal sealed record AgentStep(Guid RunId, int StepNo, string Kind, string? ToolName,
    string? Args, string? ResultSummary, long LatencyMs, string? Error);

internal sealed class AssistantEntities :
    IEntityTypeConfiguration<Conversation>, IEntityTypeConfiguration<ConversationMessage>,
    IEntityTypeConfiguration<AgentRun>, IEntityTypeConfiguration<AgentStep>
{
    public void Configure(EntityTypeBuilder<Conversation> entity)
    {
        entity.ToTable("conversations");
        entity.HasKey(row => row.ConversationId);
        entity.HasIndex(row => row.SessionId);
    }

    public void Configure(EntityTypeBuilder<ConversationMessage> entity)
    {
        entity.ToTable("messages");
        entity.HasKey(row => row.MessageId);
        entity.HasOne<Conversation>().WithMany().HasForeignKey(row => row.ConversationId);
        entity.HasIndex(row => new { row.ConversationId, row.CreatedAt });
        entity.Property(row => row.Reply).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<AgentRun> entity)
    {
        entity.ToTable("agent_runs");
        entity.HasKey(row => row.RunId);
        entity.HasOne<Conversation>().WithMany().HasForeignKey(row => row.ConversationId);
    }

    public void Configure(EntityTypeBuilder<AgentStep> entity)
    {
        entity.ToTable("agent_steps");
        entity.HasKey(row => new { row.RunId, row.StepNo });
        entity.HasOne<AgentRun>().WithMany().HasForeignKey(row => row.RunId);
        entity.Property(row => row.Args).HasColumnType("jsonb");
    }
}
