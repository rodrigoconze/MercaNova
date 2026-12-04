namespace MercaNova.Api.Importer;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Aplica las migraciones pendientes al arrancar (D18). Los tests sin base lo apagan.</summary>
    public bool MigrateOnStartup { get; set; } = true;
}

public sealed class DatasetOptions
{
    public const string SectionName = "Dataset";

    /// <summary>Ruta del xlsx (en Docker: /data/MercaNova_dataset_obligatorio_2.xlsx). Vacía = no se importa.</summary>
    public string? Path { get; set; }
}
