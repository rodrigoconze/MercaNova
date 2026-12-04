using System.Globalization;
using ClosedXML.Excel;

namespace MercaNova.Api.Importer;

/// <summary>
/// Lee el Excel del dataset (D18) por nombre de columna, no por posición. Los problemas de formato
/// (columna faltante, celda obligatoria vacía, tipo incorrecto) se acumulan en <see cref="DatasetReadResult.Errors"/>
/// junto con la hoja y la fila; la validación de consistencia la hace <see cref="DatasetValidator"/>.
/// </summary>
public static class DatasetReader
{
    public static DatasetReadResult Read(string path)
    {
        using var workbook = new XLWorkbook(path);
        var errors = new List<string>();

        var brands = ReadSheet(workbook, "Brands", errors, s => new BrandRow(
            s.RowNumber,
            s.RequiredText("brand_id"),
            s.RequiredText("brand_name"),
            s.Text("country_of_origin"),
            s.Text("positioning")));

        var categories = ReadSheet(workbook, "Categories", errors, s => new CategoryRow(
            s.RowNumber,
            s.RequiredText("category_id"),
            s.RequiredText("category_name"),
            s.RequiredText("subcategory_id"),
            s.RequiredText("subcategory_name"),
            s.Text("department"),
            s.Int("sort_order") ?? 0));

        var warehouses = ReadSheet(workbook, "Warehouses", errors, s => new WarehouseRow(
            s.RowNumber,
            s.RequiredText("warehouse_id"),
            s.RequiredText("warehouse_name"),
            s.RequiredText("city"),
            s.Text("department"),
            s.Text("country"),
            s.RequiredBool("pickup_enabled"),
            s.RequiredBool("shipping_enabled")));

        var products = ReadSheet(workbook, "Products", errors, s => new ProductRow(
            s.RowNumber,
            s.RequiredText("product_id"),
            s.RequiredText("sku"),
            s.RequiredText("name"),
            s.RequiredText("brand"),
            s.RequiredText("brand_id"),
            s.RequiredText("category"),
            s.RequiredText("subcategory"),
            s.Text("short_description"),
            s.Text("description"),
            DatasetValues.SplitList(s.Text("recommended_for")),
            DatasetValues.SplitList(s.Text("not_recommended_for")),
            DatasetValues.SplitList(s.Text("key_features")),
            DatasetValues.SplitList(s.Text("tags")),
            s.Text("color"),
            s.Decimal("weight_kg"),
            s.Decimal("width_cm"),
            s.Decimal("height_cm"),
            s.Decimal("depth_cm"),
            s.Int("warranty_months"),
            s.Int("return_days"),
            s.Decimal("rating"),
            s.Int("review_count"),
            s.Date("launch_date"),
            s.RequiredBool("active"),
            s.Text("image_url")));

        var specs = ReadSheet(workbook, "Specifications", errors, s => new SpecRow(
            s.RowNumber,
            s.RequiredText("product_id"),
            s.RequiredText("attribute_group"),
            s.RequiredText("attribute_name"),
            DatasetValues.NormalizeSpecText(s.Text("value_text")),
            s.Decimal("value_number"),
            s.Text("unit")));

        var prices = ReadSheet(workbook, "Pricing", errors, s => new PriceRow(
            s.RowNumber,
            s.RequiredText("product_id"),
            s.RequiredText("currency"),
            s.RequiredMoney("list_price"),
            s.RequiredMoney("current_price"),
            s.Int("discount_percent") ?? 0,
            s.RequiredBool("tax_included"),
            s.RequiredDateTimeUtc("price_updated_at")));

        var inventory = ReadSheet(workbook, "Inventory", errors, s => new InventoryRow(
            s.RowNumber,
            s.RequiredText("product_id"),
            s.RequiredText("warehouse_id"),
            s.RequiredInt("on_hand_qty"),
            s.RequiredInt("reserved_qty"),
            s.RequiredInt("available_qty"),
            s.RequiredText("inventory_status"),
            s.RequiredDateTimeUtc("inventory_updated_at")));

        var relations = ReadSheet(workbook, "Relations", errors, s => new RelationRow(
            s.RowNumber,
            s.RequiredText("product_id"),
            s.RequiredText("related_product_id"),
            s.RequiredText("relation_type"),
            s.Decimal("strength") ?? 0m));

        return new DatasetReadResult(
            new Dataset(brands, categories, warehouses, products, specs, prices, inventory, relations),
            errors);
    }

    private static List<T> ReadSheet<T>(XLWorkbook workbook, string sheetName, List<string> errors, Func<SheetRow, T> map)
    {
        var rows = new List<T>();
        if (!workbook.TryGetWorksheet(sheetName, out var sheet))
        {
            errors.Add($"Falta la hoja '{sheetName}'.");
            return rows;
        }

        var used = sheet.RangeUsed();
        if (used is null)
        {
            errors.Add($"La hoja '{sheetName}' está vacía.");
            return rows;
        }

        var headerRow = used.FirstRow();
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in headerRow.CellsUsed())
        {
            columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
        }

        foreach (var row in used.RowsUsed().Skip(1))
        {
            var sheetRow = new SheetRow(sheetName, row.WorksheetRow(), columns);
            var value = map(sheetRow);
            if (sheetRow.Errors.Count == 0)
            {
                rows.Add(value);
            }
            else
            {
                errors.AddRange(sheetRow.Errors);
            }
        }

        return rows;
    }

    /// <summary>Acceso tipado a las celdas de una fila; los errores quedan en <see cref="Errors"/>.</summary>
    private sealed class SheetRow(string sheet, IXLRow row, IReadOnlyDictionary<string, int> columns)
    {
        private readonly HashSet<string> _reportedMissingColumns = [];

        public int RowNumber => row.RowNumber();
        public List<string> Errors { get; } = [];

        public string? Text(string column)
        {
            var value = Cell(column);
            if (value is not { } v || v.IsBlank)
            {
                return null;
            }

            var text = v.IsText ? v.GetText() : v.ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        public string RequiredText(string column) => Text(column) ?? Missing(column, string.Empty);

        public decimal? Decimal(string column)
        {
            var value = Cell(column);
            if (value is not { } v || v.IsBlank)
            {
                return null;
            }

            if (v.IsNumber)
            {
                return (decimal)v.GetNumber();
            }

            if (v.IsText && decimal.TryParse(v.GetText(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }

            return Invalid<decimal?>(column, v, "un número", null);
        }

        public decimal RequiredMoney(string column) =>
            Decimal(column) is { } value ? Math.Round(value, 2, MidpointRounding.AwayFromZero) : Missing(column, 0m);

        public int? Int(string column)
        {
            var value = Decimal(column);
            if (value is null)
            {
                return null;
            }

            return value == decimal.Truncate(value.Value)
                ? (int)value.Value
                : Invalid<int?>(column, Cell(column)!.Value, "un entero", null);
        }

        public int RequiredInt(string column) => Int(column) ?? Missing(column, 0);

        public bool? Bool(string column)
        {
            var value = Cell(column);
            if (value is not { } v || v.IsBlank)
            {
                return null;
            }

            if (v.IsBoolean)
            {
                return v.GetBoolean();
            }

            if (v.IsText && bool.TryParse(v.GetText().Trim(), out var parsed))
            {
                return parsed;
            }

            return Invalid<bool?>(column, v, "TRUE o FALSE", null);
        }

        public bool RequiredBool(string column) => Bool(column) ?? Missing(column, false);

        /// <summary>Fechas del Excel: celda fecha o número serial (OADate). El dataset no indica zona horaria: se asume UTC.</summary>
        public DateTime? DateTimeUtc(string column)
        {
            var value = Cell(column);
            if (value is not { } v || v.IsBlank)
            {
                return null;
            }

            if (v.IsDateTime)
            {
                return DateTime.SpecifyKind(v.GetDateTime(), DateTimeKind.Utc);
            }

            if (v.IsNumber)
            {
                return DateTime.SpecifyKind(DateTime.FromOADate(v.GetNumber()), DateTimeKind.Utc);
            }

            if (v.IsText && DateTime.TryParse(
                    v.GetText(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                return parsed;
            }

            return Invalid<DateTime?>(column, v, "una fecha", null);
        }

        public DateTime RequiredDateTimeUtc(string column) => DateTimeUtc(column) ?? Missing(column, default(DateTime));

        public DateOnly? Date(string column) => DateTimeUtc(column) is { } value ? DateOnly.FromDateTime(value) : null;

        private XLCellValue? Cell(string column)
        {
            if (!columns.TryGetValue(column, out var number))
            {
                if (_reportedMissingColumns.Add(column))
                {
                    Errors.Add($"{sheet}: falta la columna '{column}'.");
                }

                return null;
            }

            return row.Cell(number).Value;
        }

        private T Missing<T>(string column, T fallback)
        {
            if (columns.ContainsKey(column))
            {
                Errors.Add($"{sheet} fila {RowNumber}: '{column}' es obligatorio y está vacío.");
            }

            return fallback;
        }

        private T Invalid<T>(string column, XLCellValue value, string expected, T fallback)
        {
            Errors.Add($"{sheet} fila {RowNumber}: '{column}' debería ser {expected} y es '{value}'.");
            return fallback;
        }
    }
}

public sealed record DatasetReadResult(Dataset Dataset, IReadOnlyList<string> Errors);

/// <summary>Reglas de normalización de valores del dataset (puras, testeables sin Excel).</summary>
public static class DatasetValues
{
    /// <summary>Las listas vienen separadas por ";" ("office work; gaming"). Vacío o null → lista vacía.</summary>
    public static IReadOnlyList<string> SplitList(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// El dataset escribe "None" en value_text para specs sin valor (Water Resistance, Backlight).
    /// Se guarda como null = "sin dato": nunca debe leerse como "No" (regla 4).
    /// </summary>
    public static string? NormalizeSpecText(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "None", StringComparison.OrdinalIgnoreCase)
            ? null
            : value.Trim();
}
