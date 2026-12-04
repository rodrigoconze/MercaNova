namespace MercaNova.Api.Catalog;

public static class CatalogEndpoints
{
    /// <param name="api">Grupo /api con la sesión ya exigida (ver Program.cs).</param>
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/warehouses", async (CatalogService catalog, CancellationToken cancellationToken) =>
                Results.Ok(await catalog.GetWarehousesAsync(cancellationToken)))
            .WithName("GetWarehouses")
            .WithTags("Catalog");

        return api;
    }
}
