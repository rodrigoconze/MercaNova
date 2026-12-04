using MercaNova.Api.Catalog;

namespace MercaNova.Api.Importer;

/// <summary>
/// Validaciones de consistencia del dataset (D18): ids únicos, relaciones válidas, stock coherente y
/// precios válidos. Devuelve todos los errores juntos para corregirlos de una vez.
/// </summary>
public static class DatasetValidator
{
    public static IReadOnlyList<string> Validate(Dataset data)
    {
        var errors = new List<string>();

        // --- Unicidad ---
        RequireUnique(errors, "Brands", data.Brands, b => b.BrandId, b => b.Row, "brand_id");
        RequireUnique(errors, "Categories", data.Categories, c => c.SubcategoryId, c => c.Row, "subcategory_id");
        RequireUnique(errors, "Categories", data.Categories, c => (c.CategoryName, c.SubcategoryName), c => c.Row, "(category_name, subcategory_name)");
        RequireUnique(errors, "Warehouses", data.Warehouses, w => w.WarehouseId, w => w.Row, "warehouse_id");
        RequireUnique(errors, "Products", data.Products, p => p.ProductId, p => p.Row, "product_id");
        RequireUnique(errors, "Products", data.Products, p => p.Sku, p => p.Row, "sku");
        RequireUnique(errors, "Specifications", data.Specs, s => (s.ProductId, s.AttributeName), s => s.Row, "(product_id, attribute_name)");
        RequireUnique(errors, "Pricing", data.Prices, p => p.ProductId, p => p.Row, "product_id");
        RequireUnique(errors, "Inventory", data.Inventory, i => (i.ProductId, i.WarehouseId), i => i.Row, "(product_id, warehouse_id)");
        RequireUnique(errors, "Relations", data.Relations, r => (r.ProductId, r.RelatedProductId, r.RelationType), r => r.Row, "(product_id, related_product_id, relation_type)");

        // --- Categorías: el id y el nombre de una categoría tienen que corresponderse 1 a 1 ---
        foreach (var group in data.Categories.GroupBy(c => c.CategoryId).Where(g => g.Select(c => c.CategoryName).Distinct().Count() > 1))
        {
            errors.Add($"Categories: la categoría {group.Key} tiene más de un nombre ({string.Join(", ", group.Select(c => c.CategoryName).Distinct())}).");
        }

        foreach (var group in data.Categories.GroupBy(c => c.CategoryName).Where(g => g.Select(c => c.CategoryId).Distinct().Count() > 1))
        {
            errors.Add($"Categories: el nombre '{group.Key}' corresponde a más de una categoría.");
        }

        // --- Relaciones entre hojas ---
        var brands = data.Brands.GroupBy(b => b.BrandId).ToDictionary(g => g.Key, g => g.First().Name);
        var categoryNames = data.Categories.Select(c => c.CategoryName).ToHashSet();
        var subcategories = data.Categories.Select(c => (c.CategoryName, c.SubcategoryName)).ToHashSet();
        var productIds = data.Products.Select(p => p.ProductId).ToHashSet();
        var warehouseIds = data.Warehouses.Select(w => w.WarehouseId).ToHashSet();

        foreach (var p in data.Products)
        {
            if (!brands.TryGetValue(p.BrandId, out var brandName))
            {
                errors.Add($"Products fila {p.Row}: brand_id '{p.BrandId}' no existe en Brands.");
            }
            else if (!string.Equals(brandName, p.BrandName, StringComparison.Ordinal))
            {
                errors.Add($"Products fila {p.Row}: brand '{p.BrandName}' no coincide con '{brandName}' de Brands ({p.BrandId}).");
            }

            if (!categoryNames.Contains(p.CategoryName))
            {
                errors.Add($"Products fila {p.Row}: category '{p.CategoryName}' no existe en Categories.");
            }
            else if (!subcategories.Contains((p.CategoryName, p.SubcategoryName)))
            {
                errors.Add($"Products fila {p.Row}: subcategory '{p.SubcategoryName}' no existe en la categoría '{p.CategoryName}'.");
            }

            if (p.Rating is < 0 or > 5)
            {
                errors.Add($"Products fila {p.Row}: rating {p.Rating} fuera de 0 a 5.");
            }
        }

        RequireProduct(errors, "Specifications", data.Specs, s => s.ProductId, s => s.Row, productIds);
        RequireProduct(errors, "Pricing", data.Prices, p => p.ProductId, p => p.Row, productIds);
        RequireProduct(errors, "Inventory", data.Inventory, i => i.ProductId, i => i.Row, productIds);
        RequireProduct(errors, "Relations", data.Relations, r => r.ProductId, r => r.Row, productIds);

        foreach (var r in data.Relations)
        {
            if (!productIds.Contains(r.RelatedProductId))
            {
                errors.Add($"Relations fila {r.Row}: related_product_id '{r.RelatedProductId}' no existe en Products.");
            }

            if (!RelationTypes.All.Contains(r.RelationType))
            {
                errors.Add($"Relations fila {r.Row}: relation_type '{r.RelationType}' desconocido.");
            }
        }

        foreach (var i in data.Inventory.Where(i => !warehouseIds.Contains(i.WarehouseId)))
        {
            errors.Add($"Inventory fila {i.Row}: warehouse_id '{i.WarehouseId}' no existe en Warehouses.");
        }

        // --- Precios: exactamente uno por producto, no negativos, actual ≤ lista ---
        var priced = data.Prices.Select(p => p.ProductId).ToHashSet();
        foreach (var p in data.Products.Where(p => !priced.Contains(p.ProductId)))
        {
            errors.Add($"Products fila {p.Row}: el producto {p.ProductId} no tiene precio en Pricing.");
        }

        foreach (var p in data.Prices)
        {
            if (p.ListPrice < 0 || p.CurrentPrice < 0)
            {
                errors.Add($"Pricing fila {p.Row}: precio negativo.");
            }
            else if (p.CurrentPrice > p.ListPrice)
            {
                errors.Add($"Pricing fila {p.Row}: current_price {p.CurrentPrice} mayor que list_price {p.ListPrice}.");
            }

            if (p.DiscountPercent is < 0 or > 100)
            {
                errors.Add($"Pricing fila {p.Row}: discount_percent {p.DiscountPercent} fuera de 0 a 100.");
            }

            if (p.Currency.Length != 3)
            {
                errors.Add($"Pricing fila {p.Row}: currency '{p.Currency}' no es un código de 3 letras.");
            }
        }

        // --- Inventario: available = on_hand − reserved, todo ≥ 0, estado conocido ---
        foreach (var i in data.Inventory)
        {
            if (i.OnHandQty < 0 || i.ReservedQty < 0 || i.AvailableQty < 0)
            {
                errors.Add($"Inventory fila {i.Row}: cantidades negativas.");
            }
            else if (i.AvailableQty != i.OnHandQty - i.ReservedQty)
            {
                errors.Add($"Inventory fila {i.Row}: available_qty {i.AvailableQty} ≠ on_hand_qty {i.OnHandQty} − reserved_qty {i.ReservedQty}.");
            }

            if (!InventoryStatus.All.Contains(i.Status))
            {
                errors.Add($"Inventory fila {i.Row}: inventory_status '{i.Status}' desconocido.");
            }
        }

        return errors;
    }

    private static void RequireUnique<T, TKey>(
        List<string> errors, string sheet, IEnumerable<T> rows, Func<T, TKey> key, Func<T, int> row, string keyName)
    {
        foreach (var group in rows.GroupBy(key).Where(g => g.Count() > 1))
        {
            errors.Add($"{sheet}: {keyName} {group.Key} repetido en las filas {string.Join(", ", group.Select(row))}.");
        }
    }

    private static void RequireProduct<T>(
        List<string> errors, string sheet, IEnumerable<T> rows, Func<T, string> productId, Func<T, int> row, IReadOnlySet<string> productIds)
    {
        foreach (var item in rows.Where(r => !productIds.Contains(productId(r))))
        {
            errors.Add($"{sheet} fila {row(item)}: product_id '{productId(item)}' no existe en Products.");
        }
    }
}
