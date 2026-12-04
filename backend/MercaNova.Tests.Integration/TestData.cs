namespace MercaNova.Tests.Integration;

internal static class TestData
{
    private const string DatasetFileName = "MercaNova_dataset_obligatorio_2.xlsx";

    /// <summary>Ruta al dataset real del repo (data/), buscándolo hacia arriba desde la carpeta de salida.</summary>
    public static string DatasetPath { get; } = FindDataset();

    private static string FindDataset()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "data", DatasetFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"No se encontró data/{DatasetFileName} subiendo desde {AppContext.BaseDirectory}.");
    }
}
