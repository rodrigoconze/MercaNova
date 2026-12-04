using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MercaNova.Tests.Integration;

/// <summary>
/// Base propia con migraciones y el dataset real importado por el arranque normal de la API (D18).
/// Pensada para tests que leen el catálogo; los que modifican stock deberían crear su propia base o
/// dejar el estado como lo encontraron.
/// </summary>
public sealed class ImportedDatabaseFixture : IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();

    public string ConnectionString { get; private set; } = string.Empty;
    public MercaNovaApiFactory Factory { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        if (!_postgres.IsAvailable)
        {
            return;
        }

        ConnectionString = await _postgres.CreateDatabaseAsync(CancellationToken.None);
        Factory = new MercaNovaApiFactory(ConnectionString, datasetPath: TestData.DatasetPath);
        // Crear el server dispara el arranque: migraciones + importación.
        _ = Factory.Server;
    }

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    public void SkipIfUnavailable() => _postgres.SkipIfUnavailable();

    /// <summary>DbContext nuevo sobre la base importada (el llamador lo descarta).</summary>
    public AsyncServiceScopeWithContext CreateDbContext()
    {
        SkipIfUnavailable();
        var scope = Factory.Services.CreateAsyncScope();
        return new AsyncServiceScopeWithContext(scope, scope.ServiceProvider.GetRequiredService<MercaNovaDbContext>());
    }
}

public sealed class AsyncServiceScopeWithContext(AsyncServiceScope scope, MercaNovaDbContext db) : IAsyncDisposable
{
    public MercaNovaDbContext Db { get; } = db;
    public IServiceProvider Services => scope.ServiceProvider;

    public ValueTask DisposeAsync() => scope.DisposeAsync();
}

internal static class DbContextTestExtensions
{
    public static IQueryable<Api.Catalog.Product> AllProducts(this MercaNovaDbContext db) =>
        db.Products.IgnoreQueryFilters([QueryFilters.ActiveProducts]);
}
