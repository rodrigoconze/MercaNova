using System.Text.Json;
using System.Text.Json.Serialization;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant.Tools;

internal interface IAssistantTool
{
    AIFunctionDeclaration Declaration { get; }
    Task<ToolResult> ExecuteAsync(IDictionary<string, object?>? arguments, ToolContext context, CancellationToken cancellationToken);
}

internal sealed record ToolContext(Guid SessionId, string UserText, IReadOnlyDictionary<string, ProductSummaryDto> Products,
    bool CartChanged, string? Provider = null, string? RequestedProductId = null, string? LastAddedProductId = null,
    CartChange? UndoChange = null);

internal sealed record ToolResult(object Payload, IReadOnlyList<ProductSummaryDto> Products, string Summary,
    object? TraceArgs = null, ComparisonDto? Comparison = null, CartDto? Cart = null, string? Error = null,
    CartDto? CartView = null, IReadOnlyList<SpecDto>? Specifications = null, string? UserError = null)
{
    public static ToolResult Rejected(string message, string code = "invalid_arguments") =>
        new(new { error = message }, [], "Rejected", Error: code);

    public static ToolResult CartRejected(ServiceError error)
    {
        var message = error.Errors?.Values.SelectMany(values => values).FirstOrDefault() ?? error.Detail ?? error.Title;
        return Rejected(message, error.Code) with { UserError = message };
    }
}

internal static class ToolArguments
{
    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static T? Read<T>(IDictionary<string, object?>? args) where T : class
    {
        try
        {
            return JsonSerializer.SerializeToElement(args ?? new Dictionary<string, object?>()).Deserialize<T>(StrictJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static AIFunctionDeclaration Declare(string name, string description, string schema)
    {
        using var document = JsonDocument.Parse(schema);
        return AIFunctionFactory.CreateDeclaration(name, description, document.RootElement.Clone());
    }

    public static T? ReadJson<T>(string json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, StrictJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool ValidId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 80 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static object ProductFacts(ProductSummaryDto product) => new
    {
        product.ProductId, product.Sku, product.Name, product.Brand, product.Category, product.Subcategory,
        product.ShortDescription, product.KeyFeatures, product.CurrentPrice, currency = "USD", product.Availability,
    };
}
