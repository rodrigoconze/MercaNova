using ClosedXML.Excel;
using MercaNova.Api.Catalog;
using MercaNova.Api.Importer;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MercaNova.Tests.Integration;

/// <summary>Importación del dataset real al arrancar (D18), sobre una base migrada.</summary>
public class DatasetImportTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup_EmptyDatabase_ImportsEverySheet()
    {
        await using var scope = fixture.CreateDbContext();
        var db = scope.Db;

        Assert.Equal(20, await db.Brands.CountAsync(Ct));
        Assert.Equal(12, await db.Categories.CountAsync(Ct));
        Assert.Equal(37, await db.Subcategories.CountAsync(Ct));
        Assert.Equal(5, await db.Warehouses.CountAsync(Ct));
        Assert.Equal(360, await db.AllProducts().CountAsync(Ct));
        Assert.Equal(3000, await db.ProductSpecs.CountAsync(Ct));
        Assert.Equal(360, await db.Prices.CountAsync(Ct));
        Assert.Equal(1800, await db.Inventory.CountAsync(Ct));
        Assert.Equal(1080, await db.ProductRelations.CountAsync(Ct));
    }

    [Fact]
    public async Task Products_DefaultQuery_ExcludesInactiveInSql()
    {
        await using var scope = fixture.CreateDbContext();
        var db = scope.Db;

        var visible = await db.Products.CountAsync(Ct);
        var inactive = await db.AllProducts().CountAsync(p => !p.Active, Ct);
        var inactiveVisible = await db.Products.AnyAsync(p => p.ProductId == "MN-HDP-0013", Ct);

        Assert.Equal(17, inactive);
        Assert.Equal(360 - 17, visible);
        Assert.False(inactiveVisible);
        Assert.Contains("WHERE", db.Products.ToQueryString());
    }

    [Fact]
    public async Task Specs_NoneInDataset_StoredAsNullMeaningNoData()
    {
        await using var scope = fixture.CreateDbContext();
        var db = scope.Db;

        var withoutValue = await db.ProductSpecs
            .Where(s => s.ValueText == null && s.ValueNumber == null)
            .GroupBy(s => s.AttributeName)
            .Select(g => new { Attribute = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Attribute, x => x.Count, Ct);
        var literalNone = await db.ProductSpecs.CountAsync(s => s.ValueText == "None", Ct);

        Assert.Equal(28, withoutValue["Water Resistance"]);
        Assert.Equal(9, withoutValue["Backlight"]);
        Assert.Equal(2, withoutValue.Count);
        Assert.Equal(0, literalNone);
    }

    [Fact]
    public async Task Product_KnownRow_MapsListsPricesAndCategory()
    {
        await using var scope = fixture.CreateDbContext();

        var product = await scope.Db.Products
            .Include(p => p.Price)
            .Include(p => p.Category)
            .SingleAsync(p => p.ProductId == "MN-MON-0001", Ct);

        Assert.Equal("MON-10000", product.Sku);
        Assert.Equal("Monitors", product.Category.Name);
        Assert.Equal(["office work", "programming", "multitasking", "gaming", "content creation"], product.RecommendedFor);
        Assert.Empty(product.NotRecommendedFor);
        Assert.Equal(468.62m, product.Price!.CurrentPrice);
        Assert.Equal(493.28m, product.Price.ListPrice);
        Assert.Equal(DateTimeKind.Utc, product.Price.UpdatedAt.Kind);
    }

    [Fact]
    public async Task Inventory_AfterImport_KeepsAvailableEqualToOnHandMinusReserved()
    {
        await using var scope = fixture.CreateDbContext();

        var inconsistent = await scope.Db.Inventory.CountAsync(i => i.AvailableQty != i.OnHandQty - i.ReservedQty, Ct);
        var activeWithoutStock = await scope.Db.Products.CountAsync(p => p.Inventory.Sum(i => i.AvailableQty) == 0, Ct);

        Assert.Equal(0, inconsistent);
        Assert.Equal(22, activeWithoutStock);
    }

    [Fact]
    public async Task Inventory_UpdateBreakingAvailableRule_IsRejectedByDatabase()
    {
        await using var scope = fixture.CreateDbContext();
        var db = scope.Db;
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var row = await db.Inventory.FirstAsync(i => i.OnHandQty > 0, Ct);

        row.AvailableQty = row.OnHandQty - row.ReservedQty + 1;
        var save = () => db.SaveChangesAsync(Ct);

        await Assert.ThrowsAsync<DbUpdateException>(save);
    }

    [Fact]
    public async Task SearchVector_EnglishQuery_MatchesActiveProducts()
    {
        await using var scope = fixture.CreateDbContext();

        // MN-MON-0001: "24-inch QHD IPS monitor with 240 Hz refresh rate."
        var matches = await scope.Db.Products
            .Where(p => p.SearchVector.Matches(EF.Functions.PlainToTsQuery("english", "QHD IPS monitors")))
            .Select(p => p.ProductId)
            .ToListAsync(Ct);

        Assert.Contains("MN-MON-0001", matches);
        Assert.All(matches, id => Assert.StartsWith("MN-MON-", id));
    }

    [Fact]
    public async Task ImportIfEmpty_DatabaseAlreadyImported_DoesNothing()
    {
        await using var scope = fixture.CreateDbContext();
        var importer = scope.Services.GetRequiredService<DatasetImporter>();

        var summary = await importer.ImportIfEmptyAsync(TestData.DatasetPath, Ct);

        Assert.False(summary.Imported);
        Assert.Equal(360, await scope.Db.AllProducts().CountAsync(Ct));
    }
}

/// <summary>Un dataset inválido detiene la importación sin escribir nada.</summary>
public class InvalidDatasetImportTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ImportIfEmpty_InventoryRowBreaksAvailableRule_ThrowsAndWritesNothing()
    {
        var connectionString = await postgres.CreateDatabaseAsync(Ct);
        var brokenPath = Path.Combine(Path.GetTempPath(), $"mercanova-broken-{Guid.NewGuid():N}.xlsx");
        using (var workbook = new XLWorkbook(TestData.DatasetPath))
        {
            // Fila 2 de Inventory: on_hand 10, reserved 3, available 7 → available 99.
            workbook.Worksheet("Inventory").Cell("E2").Value = 99;
            workbook.SaveAs(brokenPath);
        }

        try
        {
            await using var factory = new MercaNovaApiFactory(connectionString);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MercaNovaDbContext>();
            var importer = scope.ServiceProvider.GetRequiredService<DatasetImporter>();

            var error = await Assert.ThrowsAsync<DatasetValidationException>(() => importer.ImportIfEmptyAsync(brokenPath, Ct));

            Assert.Contains(error.Errors, e => e.StartsWith("Inventory fila 2: available_qty 99"));
            Assert.Equal(0, await db.Brands.CountAsync(Ct));
            Assert.Equal(0, await db.Products.IgnoreQueryFilters().CountAsync(Ct));
        }
        finally
        {
            File.Delete(brokenPath);
        }
    }
}
