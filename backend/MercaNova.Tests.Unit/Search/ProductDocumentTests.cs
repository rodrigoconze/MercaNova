using MercaNova.Api.Catalog;
using MercaNova.Api.Search;

namespace MercaNova.Tests.Unit.Search;

public class ProductDocumentTests
{
    [Fact]
    public void Create_HeadphoneWithMissingSpecs_IncludesKnownSpecsAndOmitsSubcategory()
    {
        var product = MakeHeadphones();

        var document = ProductDocument.Create(product);

        Assert.Contains("Form Factor: On-Ear", document);
        Assert.Contains("Battery: 10.5 h", document);
        Assert.DoesNotContain("Conflicting Subcategory", document);
        Assert.DoesNotContain("Water Resistance", document);
    }

    [Fact]
    public void Hash_PriceStockAndActiveChange_RemainsStable()
    {
        var product = MakeHeadphones();
        var original = ProductDocument.Hash(ProductDocument.Create(product));

        product.Price!.CurrentPrice = 199.99m;
        product.Inventory[0].AvailableQty = 0;
        product.Active = false;

        Assert.Equal(original, ProductDocument.Hash(ProductDocument.Create(product)));
    }

    [Fact]
    public void Hash_DescriptionChanges_ChangesHash()
    {
        var product = MakeHeadphones();
        var original = ProductDocument.Hash(ProductDocument.Create(product));

        product.Description = "New description.";

        Assert.NotEqual(original, ProductDocument.Hash(ProductDocument.Create(product)));
    }

    private static Product MakeHeadphones() => new()
    {
        ProductId = "P1",
        Sku = "SKU1",
        Name = "Sample Headphones",
        BrandId = "B1",
        Brand = new Brand { BrandId = "B1", Name = "Sample" },
        CategoryId = "CAT03",
        Category = new Category { CategoryId = "CAT03", Name = CatalogNames.HeadphonesCategory },
        Subcategory = "Conflicting Subcategory",
        Active = true,
        Price = new Price { ProductId = "P1", Currency = "USD", CurrentPrice = 89.99m },
        Inventory = [new Inventory { ProductId = "P1", WarehouseId = "WH1", AvailableQty = 7, Status = InventoryStatus.InStock }],
        Specs =
        [
            new ProductSpec { ProductId = "P1", AttributeName = "Water Resistance", AttributeGroup = "Build" },
            new ProductSpec { ProductId = "P1", AttributeName = "Battery", AttributeGroup = "Power", ValueNumber = 10.5m, Unit = "h" },
            new ProductSpec { ProductId = "P1", AttributeName = "Form Factor", AttributeGroup = "Audio", ValueText = "On-Ear" },
        ],
    };
}
