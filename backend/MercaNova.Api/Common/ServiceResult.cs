namespace MercaNova.Api.Common;

/// <summary>
/// Error esperado de negocio (stock insuficiente, preview vencido, ...). No es una excepción: el servicio
/// lo devuelve y el endpoint lo convierte en ProblemDetails con <see cref="Code"/>.
/// <see cref="Title"/> y <see cref="Detail"/> van en español y se pueden mostrar al usuario.
/// </summary>
public sealed record ServiceError(
    int Status,
    string Code,
    string Title,
    string? Detail = null,
    IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static ServiceError Validation(IReadOnlyDictionary<string, string[]> errors, int status = StatusCodes.Status422UnprocessableEntity) =>
        new(status, ErrorCodes.ValidationError, "Datos inválidos", "Revisá los campos marcados.", errors);

    public static ServiceError NotFound(string code, string title, string? detail = null) =>
        new(StatusCodes.Status404NotFound, code, title, detail);

    public static ServiceError Conflict(string code, string title, string? detail = null) =>
        new(StatusCodes.Status409Conflict, code, title, detail);

    public IResult ToResult()
    {
        var extensions = new Dictionary<string, object?> { ["code"] = Code };
        if (Errors is not null)
        {
            extensions["errors"] = Errors;
        }

        return Results.Problem(detail: Detail, statusCode: Status, title: Title, extensions: extensions);
    }
}

/// <summary>Resultado de un servicio: un valor o un <see cref="ServiceError"/>.</summary>
public readonly record struct ServiceResult<T>
{
    private ServiceResult(T? value, ServiceError? error)
    {
        Value = value;
        Error = error;
    }

    public T? Value { get; }
    public ServiceError? Error { get; }
    public bool IsSuccess => Error is null;

    public static implicit operator ServiceResult<T>(T value) => new(value, null);
    public static implicit operator ServiceResult<T>(ServiceError error) => new(default, error);

    /// <summary>Convierte a HTTP: <paramref name="onSuccess"/> si salió bien, ProblemDetails si no.</summary>
    public IResult ToResult(Func<T, IResult> onSuccess) =>
        Error is null ? onSuccess(Value!) : Error.ToResult();
}
