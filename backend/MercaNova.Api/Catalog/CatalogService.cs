using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Catalog;

public sealed class CatalogService(MercaNovaDbContext db)
{
    public async Task<IReadOnlyList<WarehouseDto>> GetWarehousesAsync(CancellationToken cancellationToken) =>
        await db.Warehouses
            .AsNoTracking()
            .OrderBy(w => w.WarehouseId)
            .Select(w => new WarehouseDto(w.WarehouseId, w.Name, w.City, w.Department, w.PickupEnabled))
            .ToListAsync(cancellationToken);
}
