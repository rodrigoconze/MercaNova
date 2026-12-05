using System.Threading.RateLimiting;
using MercaNova.Api.Assistant.Tools;
using MercaNova.Api.Common;
using Microsoft.AspNetCore.RateLimiting;

namespace MercaNova.Api.Assistant;

internal static class AssistantModule
{
    private const string RateLimitPolicy = "assistant-turns";

    public static IServiceCollection AddAssistantModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AgentOptions>().Bind(configuration.GetSection("Agent"))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<IAssistantTool, SearchProductsTool>();
        services.AddScoped<IAssistantTool, GetProductDetailsTool>();
        services.AddScoped<IAssistantTool, CompareProductsTool>();
        services.AddScoped<IAssistantTool, AddToCartTool>();
        services.AddScoped<IAssistantTool, EditCartItemTool>();
        services.AddScoped<IAssistantTool, UndoCartChangeTool>();
        services.AddScoped<IAssistantTool, GetCartTool>();
        services.AddScoped<AgentModel>();
        services.AddScoped<AgentLoop>();
        services.AddScoped<ConversationService>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RateLimitPolicy, context =>
                Session.TryParse(context.Request.Headers[Session.HeaderName], out var id)
                    ? RateLimitPartition.GetFixedWindowLimiter(id, _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 12,
                        Window = TimeSpan.FromMinutes(1),
                    })
                    : RateLimitPartition.GetNoLimiter(Guid.Empty));
            options.OnRejected = async (context, _) => await new ServiceError(StatusCodes.Status429TooManyRequests,
                ErrorCodes.RateLimited, "Demasiados mensajes", "Esperá un momento antes de seguir.").ToResult()
                .ExecuteAsync(context.HttpContext);
        });
        return services;
    }

    public static void MapAssistantEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/conversations", async (
            Session session, ConversationService conversations, CancellationToken token) =>
        {
            var result = await conversations.CreateAsync(session.Id, token);
            return Results.Created($"/api/conversations/{result.ConversationId}/messages", result);
        }).WithName("CreateConversation");

        api.MapGet("/conversations/{conversationId:guid}/messages", async (
            Guid conversationId, Session session, ConversationService conversations, CancellationToken token) =>
            (await conversations.ReadAsync(conversationId, session.Id, token)).ToResult(Results.Ok))
            .WithName("GetConversationMessages");

        api.MapPost("/conversations/{conversationId:guid}/messages", async (
            Guid conversationId, SendMessageRequest request, Session session, ConversationService conversations, CancellationToken token) =>
            (await conversations.SendAsync(conversationId, session.Id, request, token)).ToResult(Results.Ok))
            .WithName("SendConversationMessage").RequireRateLimiting(RateLimitPolicy);

        api.MapGet("/agent-runs/{runId:guid}", async (
            Guid runId, Session session, ConversationService conversations, CancellationToken token) =>
            (await conversations.ReadRunAsync(runId, session.Id, token)).ToResult(Results.Ok))
            .WithName("GetAgentRun");
    }
}
