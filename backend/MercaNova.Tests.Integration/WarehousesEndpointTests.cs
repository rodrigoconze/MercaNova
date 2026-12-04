using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;

namespace MercaNova.Tests.Integration;

/// <summary>GET /api/warehouses y el requisito de X-Session-Id para las rutas de negocio (D12).</summary>
public class WarehousesEndpointTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetWarehouses_ValidSession_ReturnsTheFiveWarehouses()
    {
        fixture.SkipIfUnavailable();
        using var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(Session.HeaderName, Guid.NewGuid().ToString());

        var warehouses = await client.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Ct);

        Assert.NotNull(warehouses);
        Assert.Equal(5, warehouses.Count);
        Assert.All(warehouses, w => Assert.True(w.PickupEnabled));
        Assert.Contains(warehouses, w => w is { WarehouseId: "WH-MVD-CEN", Name: "MercaNova Centro", City: "Montevideo" });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-uuid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task GetWarehouses_MissingOrInvalidSession_Returns400ValidationError(string? sessionId)
    {
        fixture.SkipIfUnavailable();
        using var client = fixture.Factory.CreateClient();
        if (sessionId is not null)
        {
            client.DefaultRequestHeaders.Add(Session.HeaderName, sessionId);
        }

        var response = await client.GetAsync("/api/warehouses", Ct);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(ErrorCodes.ValidationError, problem.RootElement.GetProperty("code").GetString());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(Session.HeaderName, out _));
        Assert.False(string.IsNullOrEmpty(problem.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task GetHealth_WithoutSession_IsNotRejected()
    {
        fixture.SkipIfUnavailable();
        using var client = fixture.Factory.CreateClient();

        var response = await client.GetAsync("/api/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
