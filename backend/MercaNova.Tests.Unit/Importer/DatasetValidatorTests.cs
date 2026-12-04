using MercaNova.Api.Catalog;
using MercaNova.Api.Importer;

namespace MercaNova.Tests.Unit.Importer;

public class DatasetValidatorTests
{
    [Fact]
    public void Validate_ConsistentDataset_ReturnsNoErrors()
    {
        var errors = DatasetValidator.Validate(DatasetBuilder.Valid());

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_DuplicatedProductId_ReportsBothRows()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Products = [.. data.Products, DatasetBuilder.Product(3, "MN-HDP-0001", "HDP-99999")] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("product_id MN-HDP-0001 repetido en las filas 2, 3"));
    }

    [Fact]
    public void Validate_DuplicatedSku_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Products = [.. data.Products, DatasetBuilder.Product(3, "MN-HDP-0002", "HDP-10000")] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("sku HDP-10000 repetido"));
    }

    [Fact]
    public void Validate_UnknownBrand_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Products = [DatasetBuilder.Product(2, "MN-HDP-0001", "HDP-10000") with { BrandId = "BR999" }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("brand_id 'BR999' no existe"));
    }

    [Fact]
    public void Validate_SubcategoryNotInCategory_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Products = [DatasetBuilder.Product(2, "MN-HDP-0001", "HDP-10000") with { SubcategoryName = "Gaming" }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("subcategory 'Gaming' no existe en la categoría 'Headphones'"));
    }

    [Theory]
    [InlineData("Specifications")]
    [InlineData("Pricing")]
    [InlineData("Inventory")]
    [InlineData("Relations")]
    public void Validate_RowReferencesUnknownProduct_ReturnsError(string sheet)
    {
        var data = DatasetBuilder.Valid();
        const string unknown = "MN-XXX-0001";
        data = sheet switch
        {
            "Specifications" => data with { Specs = [new SpecRow(9, unknown, "G", "A", "x", null, null)] },
            "Pricing" => data with { Prices = [.. data.Prices, data.Prices[0] with { Row = 9, ProductId = unknown }] },
            "Inventory" => data with { Inventory = [data.Inventory[0] with { Row = 9, ProductId = unknown }] },
            _ => data with { Relations = [new RelationRow(9, unknown, "MN-HDP-0001", RelationTypes.AlternativeTo, 0.8m)] },
        };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.StartsWith($"{sheet} fila 9: product_id '{unknown}' no existe"));
    }

    [Fact]
    public void Validate_RelationToUnknownProduct_ReturnsError()
    {
        var data = DatasetBuilder.Valid() with
        {
            Relations = [new RelationRow(2, "MN-HDP-0001", "MN-HDP-0404", RelationTypes.AccessoryFor, 0.5m)],
        };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("related_product_id 'MN-HDP-0404' no existe"));
    }

    [Fact]
    public void Validate_AvailableDifferentFromOnHandMinusReserved_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Inventory = [data.Inventory[0] with { OnHandQty = 10, ReservedQty = 3, AvailableQty = 8 }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("available_qty 8 ≠ on_hand_qty 10 − reserved_qty 3"));
    }

    [Fact]
    public void Validate_NegativeQuantities_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Inventory = [data.Inventory[0] with { OnHandQty = 0, ReservedQty = 1, AvailableQty = -1 }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("cantidades negativas"));
    }

    [Fact]
    public void Validate_UnknownWarehouse_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Inventory = [data.Inventory[0] with { WarehouseId = "WH-XXX" }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("warehouse_id 'WH-XXX' no existe"));
    }

    [Fact]
    public void Validate_ProductWithoutPrice_ReturnsError()
    {
        var data = DatasetBuilder.Valid() with { Prices = [] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("no tiene precio"));
    }

    [Fact]
    public void Validate_CurrentPriceAboveListPrice_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Prices = [data.Prices[0] with { ListPrice = 100m, CurrentPrice = 100.01m }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("current_price 100.01 mayor que list_price 100"));
    }

    [Fact]
    public void Validate_UnknownInventoryStatus_ReturnsError()
    {
        var data = DatasetBuilder.Valid();
        data = data with { Inventory = [data.Inventory[0] with { Status = "Backorder" }] };

        var errors = DatasetValidator.Validate(data);

        Assert.Contains(errors, e => e.Contains("inventory_status 'Backorder' desconocido"));
    }
}
