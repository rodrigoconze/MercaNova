using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MercaNova.Api.Catalog;

namespace MercaNova.Api.Search;

internal static class ProductDocument
{
    public static string Create(Product product)
    {
        var lines = new List<string>
        {
            $"Name: {product.Name}",
            $"Brand: {product.Brand.Name}",
            $"Category: {product.Category.Name}",
        };
        if (product.Category.Name != CatalogNames.HeadphonesCategory)
        {
            Add("Subcategory", product.Subcategory);
        }

        Add("Short description", product.ShortDescription);
        Add("Description", product.Description);
        Add("Recommended for", string.Join("; ", product.RecommendedFor));
        Add("Not recommended for", string.Join("; ", product.NotRecommendedFor));
        Add("Key features", string.Join("; ", product.KeyFeatures));

        foreach (var spec in product.Specs.OrderBy(spec => spec.AttributeName, StringComparer.Ordinal))
        {
            var value = string.IsNullOrWhiteSpace(spec.ValueText)
                ? spec.ValueNumber?.ToString(CultureInfo.InvariantCulture)
                : spec.ValueText;
            if (!string.IsNullOrWhiteSpace(value))
            {
                Add(spec.AttributeName, string.Join(' ', new[] { value, spec.Unit }.Where(part => !string.IsNullOrWhiteSpace(part))));
            }
        }

        return string.Join('\n', lines);

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add($"{label}: {value.Trim()}");
            }
        }
    }

    public static string Hash(string document) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document)));
}
