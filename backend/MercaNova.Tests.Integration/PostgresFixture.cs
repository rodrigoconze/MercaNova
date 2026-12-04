using Npgsql;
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

    /// <summary>
    /// Crea una base vacía en el contenedor y devuelve su cadena de conexión: cada clase de test que
    /// escribe datos usa la suya, así no dependen del orden ni se pisan.
    /// </summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        SkipIfUnavailable();
        var name = "test_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    public bool IsAvailable => _container is not null;

    public void SkipIfUnavailable() =>
        Assert.SkipWhen(_unavailableReason is not null, $"Docker no disponible: {_unavailableReason}");
}
