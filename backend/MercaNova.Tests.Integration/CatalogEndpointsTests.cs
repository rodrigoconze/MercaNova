using System.Net;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static MercaNova.Tests.Integration.ShopApi;

namespace MercaNova.Tests.Integration;

/// <summary>
/// Catálogo (RF-01 a RF-03): solo activos (regla 5), precio y stock del momento (regla 1), specs vacías
/// como "sin dato" (regla 4) y tipo de auricular desde las specs (regla 7).
/// </summary>
public class CatalogEndpointsTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    [Fact]
    public async Task GetCategories_ReturnsTheTwelveCategoriesWithSubcategories()
    {
        using var shop = new ShopApi(fixture);

        var categories = await ReadAsync<List<CategoryDto>>(await shop.SendAsync(HttpMethod.Get, "/api/categories"));

        Assert.Equal(12, categories.Count);
        var headphones = Assert.Single(categories, c => c.Name == CatalogNames.HeadphonesCategory);
        Assert.Equal(["Over-Ear", "On-Ear", "True Wireless"], headphones.Subcategories.Select(s => s.Name));
    }

    [Fact]
    public async Task GetProducts_AllPages_ReturnEveryActiveProductOnceAndNoInactive()
    {
        using var shop = new ShopApi(fixture);
        await using var scope = fixture.CreateDbContext();
        var activeCount = await scope.Db.Products.CountAsync(TestContext.Current.CancellationToken);

        var seen = new List<string>();
        ProductPageDto page;
        var pageNumber = 1;
        do
        {
            page = await ReadAsync<ProductPageDto>(
                await shop.SendAsync(HttpMethod.Get, $"/api/products?pageSize={ProductListQuery.MaxPageSize}&page={pageNumber++}"));
            seen.AddRange(page.Items.Select(i => i.ProductId));
        }
        while (page.Items.Count > 0);

        Assert.Equal(activeCount, page.Total);
        Assert.Equal(activeCount, seen.Count);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.DoesNotContain("MN-HDP-0013", seen);
    }

    [Fact]
    public async Task GetProducts_PriceRangeAndInStock_EveryItemComplies()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Get, "/api/products?minPrice=100&maxPrice=300&inStock=true&pageSize=48");
        var page = await ReadAsync<ProductPageDto>(response);

        Assert.NotEmpty(page.Items);
        Assert.All(page.Items, i =>
        {
            Assert.InRange(i.CurrentPrice, 100m, 300m);
            Assert.True(i.Availability.AvailableQty > 0);
        });
        Assert.Equal("none", response.Headers.GetValues(CatalogEndpoints.SearchModeHeader).Single());
    }

    [Fact]
    public async Task GetProducts_InStockFilter_ExcludesProductWithoutStock()
    {
        // MN-HDP-0016: activo y sin stock en el dataset.
        using var shop = new ShopApi(fixture);

        var all = await ReadAsync<ProductPageDto>(await shop.SendAsync(HttpMethod.Get, "/api/products?category=CAT03&pageSize=48"));
        var inStock = await ReadAsync<ProductPageDto>(await shop.SendAsync(HttpMethod.Get, "/api/products?category=CAT03&inStock=true&pageSize=48"));

        Assert.Contains(all.Items, i => i.ProductId == "MN-HDP-0016");
        Assert.DoesNotContain(inStock.Items, i => i.ProductId == "MN-HDP-0016");
        Assert.All(all.Items, i => Assert.Equal(CatalogNames.HeadphonesCategory, i.Category));
    }

    [Fact]
    public async Task GetProducts_TextQuery_UsesFullTextAndFindsMatches()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Get, "/api/products?q=monitor");
        var page = await ReadAsync<ProductPageDto>(response);

        Assert.Equal("fulltext", response.Headers.GetValues(CatalogEndpoints.SearchModeHeader).Single());
        Assert.NotEmpty(page.Items);
        Assert.Contains(page.Items, i => i.Category == "Monitors");
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    public async Task GetProducts_LikeWildcardsInQuery_MatchOnlyTheLiteralCharacter(string q)
    {
        // Hay teclados con "%" en el nombre ("... 75%"): esos sí coinciden, el resto no.
        using var shop = new ShopApi(fixture);

        var all = await ReadAsync<ProductPageDto>(await shop.SendAsync(HttpMethod.Get, "/api/products?pageSize=1"));

        var page = await ReadAsync<ProductPageDto>(
            await shop.SendAsync(HttpMethod.Get, $"/api/products?q={Uri.EscapeDataString(q)}&pageSize=48"));

        Assert.True(page.Total < all.Total, "Un comodín sin escapar devolvería todo el catálogo.");
        Assert.All(page.Items, i => Assert.Contains(q, i.Name + i.Brand, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("price_asc")]
    [InlineData("price_desc")]
    public async Task GetProducts_SortByPrice_ItemsAreOrdered(string sort)
    {
        using var shop = new ShopApi(fixture);

        var page = await ReadAsync<ProductPageDto>(await shop.SendAsync(HttpMethod.Get, $"/api/products?sort={sort}&pageSize=48"));

        var prices = page.Items.Select(i => i.CurrentPrice).ToList();
        Assert.Equal(sort == "price_asc" ? prices.Order() : prices.OrderDescending(), prices);
    }

    [Theory]
    [InlineData("minPrice=-1", "minPrice")]
    [InlineData("minPrice=50&maxPrice=10", "maxPrice")]
    [InlineData("sort=cheapest", "sort")]
    [InlineData("page=0", "page")]
    [InlineData("pageSize=49", "pageSize")]
    public async Task GetProducts_InvalidParameter_Returns400ValidationErrorForThatField(string queryString, string field)
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Get, $"/api/products?{queryString}");
        var problem = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<ProblemWithErrors>(
            response.Content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, problem!.Code);
        Assert.Equal([field], problem.Errors.Keys);
    }

    [Fact]
    public async Task GetProducts_NonNumericPrice_Returns400ValidationError()
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Get, "/api/products?minPrice=abc");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task GetProduct_Active_ReturnsCurrentPriceStockAndSpecs()
    {
        await ShopDb.SetPriceAsync(fixture, "MN-LAP-0001", 777.77m);
        await ShopDb.SetStockAsync(fixture, "MN-LAP-0001", (Centro, 2));
        using var shop = new ShopApi(fixture);

        var product = await ReadAsync<ProductDetailDto>(await shop.SendAsync(HttpMethod.Get, "/api/products/MN-LAP-0001"));

        Assert.Equal(777.77m, product.CurrentPrice);
        Assert.Equal(new AvailabilityDto(2, AvailabilityDto.LowStock), product.Availability);
        Assert.NotEmpty(product.Specs);
        Assert.NotNull(product.Description);
    }

    [Fact]
    public async Task GetProduct_SpecWithoutValue_IsReportedAsNoData()
    {
        await using var scope = fixture.CreateDbContext();
        var empty = await scope.Db.ProductSpecs
            .Where(s => s.ValueText == null && s.ValueNumber == null)
            .Join(scope.Db.Products, s => s.ProductId, p => p.ProductId, (s, p) => s)
            .FirstAsync(TestContext.Current.CancellationToken);
        using var shop = new ShopApi(fixture);

        var product = await ReadAsync<ProductDetailDto>(await shop.SendAsync(HttpMethod.Get, $"/api/products/{empty.ProductId}"));

        var spec = Assert.Single(product.Specs, s => s.Name == empty.AttributeName);
        Assert.False(spec.HasValue);
        Assert.Null(spec.ValueText);
        Assert.Null(spec.ValueNumber);
    }

    [Theory]
    [InlineData("MN-HDP-0013")] // inactivo
    [InlineData("MN-NOPE-0001")]
    public async Task GetProduct_InactiveOrUnknown_Returns404ProductNotFound(string productId)
    {
        using var shop = new ShopApi(fixture);

        var response = await shop.SendAsync(HttpMethod.Get, $"/api/products/{productId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ErrorCodes.ProductNotFound, await ReadCodeAsync(response));
    }

    [Fact]
    public async Task GetProduct_Headphones_SubcategoryComesFromFormFactorSpec()
    {
        await using var scope = fixture.CreateDbContext();
        var mismatch = await scope.Db.Products
            .Where(p => p.Category.Name == CatalogNames.HeadphonesCategory)
            .SelectMany(p => p.Specs
                .Where(s => s.AttributeName == CatalogNames.FormFactorSpec && s.ValueText != p.Subcategory)
                .Select(s => new { p.ProductId, FormFactor = s.ValueText, p.Subcategory }))
            .FirstAsync(TestContext.Current.CancellationToken);
        using var shop = new ShopApi(fixture);

        var product = await ReadAsync<ProductDetailDto>(await shop.SendAsync(HttpMethod.Get, $"/api/products/{mismatch.ProductId}"));

        Assert.Equal(mismatch.FormFactor, product.Subcategory);
        Assert.NotEqual(mismatch.Subcategory, product.Subcategory);
    }

    [Fact]
    public async Task GetProduct_Alternatives_ExcludeInactiveAndOutOfStock()
    {
        await using var scope = fixture.CreateDbContext();
        var ct = TestContext.Current.CancellationToken;
        var withTwo = await scope.Db.ProductRelations
            .IgnoreQueryFilters([QueryFilters.ActiveProducts])
            .Where(r => r.RelationType == RelationTypes.AlternativeTo && r.ProductId.StartsWith("MN-SPK-"))
            .GroupBy(r => r.ProductId)
            .Where(g => g.Count() == 2)
            .Select(g => new { ProductId = g.Key, Related = g.Select(r => r.RelatedProductId).OrderBy(id => id).ToList() })
            .FirstAsync(ct);
        var (outOfStock, inactive) = (withTwo.Related[0], withTwo.Related[1]);
        await ShopDb.SetStockAsync(fixture, withTwo.ProductId, (Centro, 5));
        await ShopDb.SetStockAsync(fixture, outOfStock);
        await ShopDb.SetActiveAsync(fixture, inactive, false);
        using var shop = new ShopApi(fixture);

        var product = await ReadAsync<ProductDetailDto>(await shop.SendAsync(HttpMethod.Get, $"/api/products/{withTwo.ProductId}"));

        Assert.DoesNotContain(product.Alternatives, a => a.ProductId == outOfStock || a.ProductId == inactive);
    }

    [Fact]
    public async Task GetProduct_Accessories_AreTheRelatedProductsOfTheRelation()
    {
        await using var scope = fixture.CreateDbContext();
        var expected = await scope.Db.ProductRelations
            .Where(r => r.ProductId == "MN-LAP-0002" && r.RelationType == RelationTypes.AccessoryFor)
            .Join(scope.Db.Products, r => r.RelatedProductId, p => p.ProductId, (r, p) => p.ProductId)
            .ToListAsync(TestContext.Current.CancellationToken);
        using var shop = new ShopApi(fixture);

        var product = await ReadAsync<ProductDetailDto>(await shop.SendAsync(HttpMethod.Get, "/api/products/MN-LAP-0002"));

        Assert.NotEmpty(expected);
        Assert.Equal(expected.Order(), product.Accessories.Select(a => a.ProductId).Order());
    }

    private sealed record ProblemWithErrors(string Code, Dictionary<string, string[]> Errors);
}
