using Testcontainers.PostgreSql;

namespace MercaNova.Tests.Integration;

/// <summary>
/// Postgres + pgvector real en un contenedor, compartido por las clases de test que lo usan.
/// Si Docker no está disponible, los tests se saltan con el motivo (no fallan en silencio).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "pgvector/pgvector:0.8.7-pg18";

    private PostgreSqlContainer? _container;
    private string? _unavailableReason;

    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("El contenedor de Postgres no está iniciado.");

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder(Image).Build();
            await _container.StartAsync();
        }
        catch (Exception ex)
        {
            _unavailableReason = ex.Message;
            _container = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public void SkipIfUnavailable() =>
        Assert.SkipWhen(_unavailableReason is not null, $"Docker no disponible: {_unavailableReason}");
}
