using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Importer;

public static class ImporterModule
{
    public static IServiceCollection AddImporterModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));
        services.Configure<DatasetOptions>(configuration.GetSection(DatasetOptions.SectionName));
        services.AddScoped<DatasetImporter>();
        return services;
    }

    /// <summary>
    /// Al arrancar (D18): aplica migraciones y, si la base está vacía y hay dataset configurado, lo importa.
    /// Si el dataset no pasa las validaciones, la app no arranca: el error dice qué corregir.
    /// </summary>
    public static async Task InitializeDatabaseAsync(this WebApplication app, CancellationToken cancellationToken = default)
    {
        var database = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!database.MigrateOnStartup)
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");
        var db = scope.ServiceProvider.GetRequiredService<MercaNovaDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Database migrations applied");

        var dataset = scope.ServiceProvider.GetRequiredService<IOptions<DatasetOptions>>().Value;
        if (string.IsNullOrWhiteSpace(dataset.Path))
        {
            logger.LogWarning("Dataset__Path is not set: the catalog will stay empty");
            return;
        }

        try
        {
            await scope.ServiceProvider.GetRequiredService<DatasetImporter>().ImportIfEmptyAsync(dataset.Path, cancellationToken);
        }
        catch (DatasetValidationException ex)
        {
            // Se registra acá porque en el arranque no hay UseExceptionHandler: sin este log, el error
            // saldría como texto suelto fuera del JSON. Se relanza para que la app no arranque.
            logger.LogError(ex, "Dataset validation failed with {ErrorCount} errors", ex.Errors.Count);
            throw;
        }
    }
}
