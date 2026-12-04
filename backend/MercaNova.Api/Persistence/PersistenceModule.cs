using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace MercaNova.Api.Persistence;

public static class PersistenceModule
{
    public static IServiceCollection AddPersistenceModule(this IServiceCollection services, string connectionString)
    {
        // Un único data source compartido por EF Core y por las consultas SQL explícitas (búsqueda, bloqueo del checkout).
        services.AddSingleton(_ =>
        {
            var dataSource = new NpgsqlDataSourceBuilder(connectionString);
            dataSource.UseVector();
            return dataSource.Build();
        });
        services.AddDbContext<MercaNovaDbContext>((sp, options) => options
            .UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), options => options.UseVector())
            // Intencional: con el filtro de activos, inventario, relaciones y líneas de carrito de un producto
            // inactivo quedan afuera de las consultas que navegan al producto (regla 5). Donde haga falta verlas,
            // se usa IgnoreQueryFilters([QueryFilters.ActiveProducts]).
            .ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning)));
        return services;
    }
}
