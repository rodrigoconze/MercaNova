namespace MercaNova.Api.Importer;

/// <summary>El dataset no cumple las validaciones (D18): la importación se detiene sin escribir nada.</summary>
public sealed class DatasetValidationException(IReadOnlyList<string> errors)
    : Exception(BuildMessage(errors))
{
    private const int MaxErrorsInMessage = 20;

    public IReadOnlyList<string> Errors { get; } = errors;

    private static string BuildMessage(IReadOnlyList<string> errors)
    {
        var shown = string.Join(Environment.NewLine, errors.Take(MaxErrorsInMessage).Select(e => "  - " + e));
        var more = errors.Count > MaxErrorsInMessage ? $"{Environment.NewLine}  ... y {errors.Count - MaxErrorsInMessage} más" : string.Empty;
        return $"El dataset tiene {errors.Count} error(es) y no se importó:{Environment.NewLine}{shown}{more}";
    }
}
