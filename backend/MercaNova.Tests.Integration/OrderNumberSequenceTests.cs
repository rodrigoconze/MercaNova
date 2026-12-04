using MercaNova.Api.Checkout;
using MercaNova.Api.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace MercaNova.Tests.Integration;

/// <summary>La secuencia de números de orden no repite valores aunque se pidan en paralelo (D13).</summary>
public class OrderNumberSequenceTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    [Fact]
    public async Task NextAsync_TwentyParallelRequests_ReturnsDistinctFormattedNumbers()
    {
        fixture.SkipIfUnavailable();
        var ct = TestContext.Current.CancellationToken;

        var numbers = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MercaNovaDbContext>();
            return await OrderNumbers.NextAsync(db, ct);
        }));

        Assert.Equal(20, numbers.Distinct().Count());
        Assert.All(numbers, n => Assert.Matches(@"^MN-\d{6,}$", n));
    }
}
