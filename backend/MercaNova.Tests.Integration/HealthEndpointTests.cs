using System.Net;
using System.Net.Http.Json;
using MercaNova.Api.Observability;

namespace MercaNova.Tests.Integration;

public class HealthEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task GetHealth_DatabaseUpAndApiKeySet_Returns200Ok()
    {
        postgres.SkipIfUnavailable();
        await using var factory = new MercaNovaApiFactory(postgres.ConnectionString, geminiApiKey: "test-key");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(body);
        Assert.True(body.Database);
        Assert.True(body.LlmConfigured);
        Assert.Equal(HealthReport.Ok, body.Status);
    }

    [Fact]
    public async Task GetHealth_DatabaseUpWithoutApiKey_Returns200Degraded()
    {
        postgres.SkipIfUnavailable();
        await using var factory = new MercaNovaApiFactory(postgres.ConnectionString);
        using var client = factory.CreateClient();

        var body = await client.GetFromJsonAsync<HealthResponse>("/api/health", TestContext.Current.CancellationToken);

        Assert.NotNull(body);
        Assert.True(body.Database);
        Assert.False(body.LlmConfigured);
        Assert.Equal(HealthReport.Degraded, body.Status);
    }
}

public class HealthEndpointWithoutDatabaseTests
{
    [Fact]
    public async Task GetHealth_DatabaseUnreachable_Returns503Degraded()
    {
        // Puerto 1 en localhost: no hay Postgres; no requiere Docker.
        await using var factory = new MercaNovaApiFactory(
            "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2",
            geminiApiKey: "test-key",
            migrateOnStartup: false);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(body);
        Assert.False(body.Database);
        Assert.Equal(HealthReport.Degraded, body.Status);
    }
}
