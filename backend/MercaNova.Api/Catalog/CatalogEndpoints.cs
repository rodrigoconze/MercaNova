namespace MercaNova.Api.Catalog;

public static class CatalogEndpoints
{
    public const string SearchModeHeader = "X-Search-Mode";

    /// <param name="api">Grupo /api con la sesión ya exigida (ver Program.cs).</param>
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("").WithTags("Catalog");

        catalog.MapGet("/categories", async (CatalogService service, CancellationToken cancellationToken) =>
                Results.Ok(await service.GetCategoriesAsync(cancellationToken)))
            .WithName("GetCategories");

        catalog.MapGet("/products", async (
                    [AsParameters] ProductListQuery query, HttpResponse response, CatalogService service,
                    CancellationToken cancellationToken) =>
                (await service.SearchProductsAsync(query, cancellationToken)).ToResult(result =>
                {
                    response.Headers[SearchModeHeader] = result.SearchMode;
                    return Results.Ok(result.Page);
                }))
            .WithName("GetProducts");

        catalog.MapGet("/products/{productId}", async (
                    string productId, CatalogService service, CancellationToken cancellationToken) =>
                (await service.GetProductAsync(productId, cancellationToken)).ToResult(Results.Ok))
            .WithName("GetProduct");

        catalog.MapGet("/warehouses", async (CatalogService service, CancellationToken cancellationToken) =>
                Results.Ok(await service.GetWarehousesAsync(cancellationToken)))
            .WithName("GetWarehouses");

        return api;
    }
}
