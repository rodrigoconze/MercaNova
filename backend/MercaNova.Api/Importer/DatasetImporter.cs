using MercaNova.Api.Catalog;
using MercaNova.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MercaNova.Api.Importer;

public sealed record ImportSummary(
    bool Imported, int Brands, int Categories, int Subcategories, int Warehouses, int Products, int InactiveProducts,
    int Specs, int SpecsWithoutValue, int Prices, int InventoryRows, int Relations);

/// <summary>
/// Importa el dataset si la base no tiene productos (D18). Lee, valida y recién entonces escribe todo
/// en una única transacción: si algo falla no queda una importación a medias.
/// </summary>
public sealed class DatasetImporter(MercaNovaDbContext db, ILogger<DatasetImporter> logger)
{
    public async Task<ImportSummary> ImportIfEmptyAsync(string path, CancellationToken cancellationToken)
    {
        if (await db.Products.IgnoreQueryFilters().AnyAsync(cancellationToken))
        {
            logger.LogInformation("Dataset import skipped: the database already has products");
            return new ImportSummary(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No se encontró el dataset en '{path}' (variable Dataset__Path).", path);
        }

        var read = DatasetReader.Read(path);
        var errors = read.Errors.Concat(DatasetValidator.Validate(read.Dataset)).ToList();
        if (errors.Count > 0)
        {
            throw new DatasetValidationException(errors);
        }

        var summary = await WriteAsync(read.Dataset, cancellationToken);
        logger.LogInformation(
            "Dataset imported: {Products} products ({InactiveProducts} inactive), {Specs} specs ({SpecsWithoutValue} without value), " +
            "{InventoryRows} inventory rows, {Relations} relations",
            summary.Products, summary.InactiveProducts, summary.Specs, summary.SpecsWithoutValue, summary.InventoryRows, summary.Relations);
        return summary;
    }

    private async Task<ImportSummary> WriteAsync(Dataset data, CancellationToken cancellationToken)
    {
        var categoryIdsByName = data.Categories
            .GroupBy(c => c.CategoryName)
            .ToDictionary(g => g.Key, g => g.First().CategoryId);

        var brands = data.Brands.Select(b => new Brand
        {
            BrandId = b.BrandId,
            Name = b.Name,
            CountryOfOrigin = b.CountryOfOrigin,
            Positioning = b.Positioning,
        }).ToList();

        var categories = data.Categories
            .GroupBy(c => c.CategoryId)
            .Select(g => new Category
            {
                CategoryId = g.Key,
                Name = g.First().CategoryName,
                Department = g.First().Department,
                Subcategories = g.Select(s => new Subcategory
                {
                    SubcategoryId = s.SubcategoryId,
                    CategoryId = g.Key,
                    Name = s.SubcategoryName,
                    SortOrder = s.SortOrder,
                }).ToList(),
            }).ToList();

        var warehouses = data.Warehouses.Select(w => new Warehouse
        {
            WarehouseId = w.WarehouseId,
            Name = w.Name,
            City = w.City,
            Department = w.Department,
            Country = w.Country,
            PickupEnabled = w.PickupEnabled,
            ShippingEnabled = w.ShippingEnabled,
        }).ToList();

        var products = data.Products.Select(p => new Product
        {
            ProductId = p.ProductId,
            Sku = p.Sku,
            Name = p.Name,
            BrandId = p.BrandId,
            CategoryId = categoryIdsByName[p.CategoryName],
            Subcategory = p.SubcategoryName,
            ShortDescription = p.ShortDescription,
            Description = p.Description,
            RecommendedFor = [.. p.RecommendedFor],
            NotRecommendedFor = [.. p.NotRecommendedFor],
            KeyFeatures = [.. p.KeyFeatures],
            Tags = [.. p.Tags],
            Color = p.Color,
            WeightKg = p.WeightKg,
            WidthCm = p.WidthCm,
            HeightCm = p.HeightCm,
            DepthCm = p.DepthCm,
            WarrantyMonths = p.WarrantyMonths,
            ReturnDays = p.ReturnDays,
            Rating = p.Rating,
            ReviewCount = p.ReviewCount,
            LaunchDate = p.LaunchDate,
            Active = p.Active,
            ImageUrl = p.ImageUrl,
        }).ToList();

        var specs = data.Specs.Select(s => new ProductSpec
        {
            ProductId = s.ProductId,
            AttributeGroup = s.AttributeGroup,
            AttributeName = s.AttributeName,
            ValueText = s.ValueText,
            ValueNumber = s.ValueNumber,
            Unit = s.Unit,
        }).ToList();

        var prices = data.Prices.Select(p => new Price
        {
            ProductId = p.ProductId,
            Currency = p.Currency,
            ListPrice = p.ListPrice,
            CurrentPrice = p.CurrentPrice,
            DiscountPercent = p.DiscountPercent,
            TaxIncluded = p.TaxIncluded,
            UpdatedAt = p.UpdatedAt,
        }).ToList();

        var inventory = data.Inventory.Select(i => new Inventory
        {
            ProductId = i.ProductId,
            WarehouseId = i.WarehouseId,
            OnHandQty = i.OnHandQty,
            ReservedQty = i.ReservedQty,
            AvailableQty = i.AvailableQty,
            Status = i.Status,
            UpdatedAt = i.UpdatedAt,
        }).ToList();

        var relations = data.Relations.Select(r => new ProductRelation
        {
            ProductId = r.ProductId,
            RelatedProductId = r.RelatedProductId,
            RelationType = r.RelationType,
            Strength = r.Strength,
        }).ToList();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            db.AddRange(brands);
            db.AddRange(categories);
            db.AddRange(warehouses);
            db.AddRange(products);
            db.AddRange(specs);
            db.AddRange(prices);
            db.AddRange(inventory);
            db.AddRange(relations);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = true;
            db.ChangeTracker.Clear();
        }

        return new ImportSummary(
            Imported: true,
            Brands: brands.Count,
            Categories: categories.Count,
            Subcategories: categories.Sum(c => c.Subcategories.Count),
            Warehouses: warehouses.Count,
            Products: products.Count,
            InactiveProducts: products.Count(p => !p.Active),
            Specs: specs.Count,
            SpecsWithoutValue: specs.Count(s => !s.HasValue),
            Prices: prices.Count,
            InventoryRows: inventory.Count,
            Relations: relations.Count);
    }
}
