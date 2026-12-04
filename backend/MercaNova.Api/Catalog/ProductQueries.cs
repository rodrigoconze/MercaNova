using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Catalog;

public static class ProductQueries
{
    /// <summary>Carga lo necesario para <see cref="ProductSummaryDto.From"/>, incluido el stock por depósito.</summary>
    public static IQueryable<Product> WithSummaryData(this IQueryable<Product> products) =>
        products
            .Include(p => p.Brand)
            .Include(p => p.Category)
            .Include(p => p.Price)
            .Include(p => p.Inventory)
            .ThenInclude(i => i.Warehouse)
            .AsSplitQuery();
}
