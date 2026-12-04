using MercaNova.Api.Catalog;
using MercaNova.Api.Importer;

namespace MercaNova.Tests.Unit.Importer;

/// <summary>Dataset mínimo y consistente; cada test le aplica una sola alteración.</summary>
internal static class DatasetBuilder
{
    public static Dataset Valid() => new(
        Brands: [new BrandRow(2, "BR001", "NovaTech", "Uruguay", "balanced")],
        Categories: [new CategoryRow(2, "CAT03", "Headphones", "SUB007", "Wireless", "Electronics", 31)],
        Warehouses: [new WarehouseRow(2, "WH-MVD-CEN", "MercaNova Centro", "Montevideo", "Montevideo", "Uruguay", true, true)],
        Products: [Product(2, "MN-HDP-0001", "HDP-10000")],
        Specs: [new SpecRow(2, "MN-HDP-0001", "Durability", "Water Resistance", null, null, null)],
        Prices: [new PriceRow(2, "MN-HDP-0001", "USD", 100m, 90m, 10, true, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc))],
        Inventory: [new InventoryRow(2, "MN-HDP-0001", "WH-MVD-CEN", 10, 3, 7, InventoryStatus.InStock, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc))],
        Relations: []);

    public static ProductRow Product(int row, string productId, string sku) => new(
        row, productId, sku, "Aether Pulse", "NovaTech", "BR001", "Headphones", "Wireless",
        "Short", "Long", ["travel"], [], ["ANC"], ["headphones"], "Black",
        0.25m, 15m, 18m, 8m, 12, 30, 4.5m, 100, new DateOnly(2025, 6, 1), true, "https://placehold.co/800x600");
}
