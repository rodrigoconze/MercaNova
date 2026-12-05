using System.Text.Json;
using MercaNova.Api.Catalog;

namespace MercaNova.Api.Assistant;

internal sealed record CatalogSearchMemory(
    string? CategoryId, string? BrandId, string? ExcludedBrandId,
    decimal? MinPrice, decimal? MaxPrice, int Limit, bool InStockOnly,
    string? Sort, ProductSpecFilter[]? Specs)
{
    public bool HasUsbCCharging() => Specs?.Any(spec => spec.Name == "USB-C Charging" &&
        string.Equals(spec.Value, "Yes", StringComparison.OrdinalIgnoreCase)) == true;

    public bool HasScreenSize() => Specs?.Any(spec => spec.Name == "Screen Size") == true;

    public Dictionary<string, object?> Refine(Dictionary<string, object?> changes)
    {
        var filters = new Dictionary<string, object?>
        {
            ["category"] = CategoryId,
            ["brand"] = BrandId,
            ["excludeBrand"] = ExcludedBrandId,
            ["minPrice"] = MinPrice,
            ["maxPrice"] = MaxPrice,
            ["limit"] = Limit,
            ["inStockOnly"] = InStockOnly,
            ["sort"] = Sort,
            ["specFilters"] = JsonSerializer.SerializeToElement(Specs, JsonSerializerOptions.Web),
        };

        foreach (var change in changes)
        {
            filters[change.Key] = change.Value;
        }

        if (Specs is { Length: > 0 } && changes.TryGetValue("specFilters", out var value) &&
            value is JsonElement { ValueKind: JsonValueKind.Array } updated)
        {
            // La herramienta vuelve a validar los nombres, tipos y rangos antes de consultar la base.
            var changedNames = updated.EnumerateArray()
                .Where(spec => spec.ValueKind == JsonValueKind.Object &&
                    spec.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                .Select(spec => spec.GetProperty("name").GetString()!.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            filters["specFilters"] = updated.EnumerateArray()
                .Concat(Specs.Where(spec => !changedNames.Contains(spec.Name))
                    .Select(spec => JsonSerializer.SerializeToElement(spec, JsonSerializerOptions.Web))).ToArray();
        }

        return filters;
    }
}
