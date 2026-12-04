using System.Reflection;

namespace MercaNova.Api.Common;

/// <summary>
/// Sesión anónima identificada por el header X-Session-Id (D12). No es un mecanismo de seguridad.
/// Se declara como parámetro del handler (<c>Session session</c>); el grupo de rutas tiene que usar
/// <see cref="SessionEndpointExtensions.RequireSession"/>, que rechaza el request si falta o no es un UUID.
/// </summary>
public sealed record Session(Guid Id)
{
    public const string HeaderName = "X-Session-Id";

    public static bool TryParse(string? value, out Guid sessionId)
    {
        sessionId = Guid.Empty;
        return !string.IsNullOrWhiteSpace(value)
            && Guid.TryParse(value.Trim(), out sessionId)
            && sessionId != Guid.Empty;
    }

    /// <summary>
    /// Binding de Minimal APIs. Nunca devuelve null: si lo hiciera, Minimal APIs respondería 400 sin
    /// ProblemDetails antes de correr el filtro. Con un header inválido el filtro corta antes del handler,
    /// así que un handler nunca recibe <see cref="Guid.Empty"/>.
    /// </summary>
    public static ValueTask<Session?> BindAsync(HttpContext context, ParameterInfo parameter) =>
        ValueTask.FromResult<Session?>(new Session(
            TryParse(context.Request.Headers[HeaderName], out var id) ? id : Guid.Empty));
}

internal sealed class SessionEndpointFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!Session.TryParse(context.HttpContext.Request.Headers[Session.HeaderName], out _))
        {
            return ServiceError.Validation(
                new Dictionary<string, string[]>
                {
                    [Session.HeaderName] = ["El header X-Session-Id es obligatorio y debe ser un UUID."],
                },
                StatusCodes.Status400BadRequest).ToResult();
        }

        return await next(context);
    }
}

public static class SessionEndpointExtensions
{
    /// <summary>Exige X-Session-Id válido en todas las rutas del grupo (todas salvo /api/health).</summary>
    public static RouteGroupBuilder RequireSession(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter<SessionEndpointFilter>();
        return group;
    }
}
