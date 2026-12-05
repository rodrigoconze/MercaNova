using MercaNova.Api.Assistant.Tools;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Common;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Assistant;

internal sealed record CartToolOutcome(AgentOutput? Output, CartDto? Snapshot = null, CartDto? Updated = null,
    IReadOnlyList<ProductSummaryDto>? Candidates = null, int? PendingAddQuantity = null);

internal sealed class CartToolWorkflow(
    Func<FunctionCallContent, string?, Task<ToolResult>> dispatch,
    Func<string, IReadOnlyList<string>?, Task<ToolResult?>> findProducts,
    Func<string, ProductSummaryDto?> verifiedProduct,
    IReadOnlyList<string>? latestProducts)
{
    public async Task<CartToolOutcome> AddAsync(string id, int quantity)
    {
        if (quantity is < ShoppingCart.MinQuantity or > ShoppingCart.MaxQuantity)
        {
            return Answer("Podés agregar entre 1 y 10 unidades por producto.");
        }

        var arguments = new Dictionary<string, object?> { ["productId"] = id };
        if (verifiedProduct(id) is null)
        {
            await CallAsync(GetProductDetailsTool.Name, arguments);
        }

        if (verifiedProduct(id) is not { } product)
        {
            return Answer("Ese producto ya no figura en el catálogo activo.");
        }

        arguments["quantity"] = quantity;
        var result = await CallAsync(AddToCartTool.Name, arguments, id);
        var line = result.Cart?.Lines.FirstOrDefault(item => item.Product.ProductId == id);
        var message = line is not null
            ? $"Agregué {quantity} {(quantity == 1 ? "unidad" : "unidades")} de {product.Name}. Ahora tenés {line.Quantity} en el carrito."
            : result.UserError ?? "No pude agregar la cantidad solicitada.";
        return new CartToolOutcome(new AgentOutput(message, [id], null, null), Updated: result.Cart);
    }

    public async Task<CartToolOutcome> AddNamedAsync(string name, int quantity)
    {
        if (quantity is < ShoppingCart.MinQuantity or > ShoppingCart.MaxQuantity)
        {
            return Answer("Podés agregar entre 1 y 10 unidades por producto.");
        }

        if (latestProducts is [var only] && IsReference(name))
        {
            return await AddAsync(only, quantity);
        }

        if (name.Length is < 3 or > 120)
        {
            return UnknownAdd(quantity);
        }

        var snapshot = (await CallAsync(GetCartTool.Name)).CartView;
        var candidates = MatchCartProduct(name, snapshot);
        if (candidates.Count == 0)
        {
            candidates = (await findProducts(name, latestProducts))?.Products ?? [];
        }

        if (candidates is [var selected])
        {
            return (await AddAsync(selected.ProductId, quantity)) with { Snapshot = snapshot };
        }

        return (candidates.Count > 1 ? OfferOptions(candidates, quantity) : UnknownAdd(quantity)) with { Snapshot = snapshot };
    }

    public async Task<CartToolOutcome> EditAsync(CartEditRequest edit)
    {
        if (edit.Quantity is < ShoppingCart.MinQuantity or > ShoppingCart.MaxQuantity)
        {
            return Answer("Indicá una cantidad entre 1 y 10 unidades.");
        }

        var snapshot = (await CallAsync(GetCartTool.Name)).CartView;
        var id = CatalogSearchPlan.ResolveProduct(edit.Name, snapshot?.Lines.Select(line => line.Product.ProductId).ToArray());
        IReadOnlyList<ProductSummaryDto> candidates = id is null ? MatchCartProduct(edit.Name, snapshot) : [];
        if (id is null && candidates.Count == 0 && edit.Operation == "set")
        {
            candidates = (await findProducts(edit.Name, latestProducts))?.Products ?? [];
        }

        if (id is null && candidates is [var selected])
        {
            id = selected.ProductId;
        }
        if (id is null)
        {
            var message = candidates.Count == 0 ? "No encontré ese producto para aplicar el cambio."
                : "Hay más de un producto posible. Repetí el pedido con el SKU o código del que querés modificar.";
            return new CartToolOutcome(new AgentOutput(message, candidates.Select(product => product.ProductId).ToList(), null, null),
                snapshot, Candidates: candidates);
        }

        var result = await CallAsync(EditCartItemTool.Name,
            new Dictionary<string, object?> { ["productId"] = id, ["operation"] = edit.Operation, ["quantity"] = edit.Quantity }, id);
        var line = result.Cart?.Lines.FirstOrDefault(item => item.Product.ProductId == id);
        var confirmation = result.Cart is null ? result.UserError ?? "No pude modificar el carrito."
            : line is null ? "Quité el producto del carrito."
            : $"Actualicé el carrito. Ahora tenés {line.Quantity} {(line.Quantity == 1 ? "unidad" : "unidades")} de {line.Product.Name}.";
        return new CartToolOutcome(new AgentOutput(confirmation, [], null, null), snapshot, result.Cart);
    }

    public async Task<CartToolOutcome> UndoAsync()
    {
        var result = await CallAsync(UndoCartChangeTool.Name);
        var snapshot = result.Cart is null ? (await CallAsync(GetCartTool.Name)).CartView : null;
        var message = result.Cart is null ? result.UserError ?? "No pude deshacer el último cambio."
            : "Deshice el último cambio. Tu carrito está actualizado.";
        return new CartToolOutcome(new AgentOutput(message, [], null, null), snapshot, result.Cart);
    }

    public async Task<CartToolOutcome> SummaryAsync(string action)
    {
        if ((await CallAsync(GetCartTool.Name)).CartView is not { } snapshot)
        {
            return new CartToolOutcome(null);
        }

        var hasIssues = snapshot.Lines.Any(line => line.Issue is not null);
        var message = snapshot.ItemCount == 0 ? "Tu carrito está vacío. Podés elegir un producto antes de continuar."
            : hasIssues ? "Hay productos que requieren revisión. Abrí el carrito para ver el detalle."
            : action == "checkout" ? "Tu carrito está listo. Elegí «Iniciar compra» para completar tus datos y revisar el pedido acá en el chat."
            : "Este es el resumen actual de tu carrito. Podés agregar más productos o continuar con la compra.";
        var next = snapshot.ItemCount > 0 && !hasIssues ? "checkout" : "cart";
        return new CartToolOutcome(new AgentOutput(message, [], null, null, next), snapshot);
    }

    public static CartToolOutcome OfferOptions(IReadOnlyList<ProductSummaryDto> matches, int? pendingQuantity = null)
    {
        var message = pendingQuantity is not null ? "Encontré varias versiones y tengo anotada la cantidad."
            : matches.Count == 1
            ? "Encontré este producto. Si es el que querés comprar, decime «Agregá ese al carrito»."
            : "Encontré varias versiones. Elegí una por su posición, por ejemplo «Agregá la primera al carrito».";
        var question = pendingQuantity is null ? null : "¿Cuál querés agregar? Respondé por posición, por ejemplo «la primera».";
        return new CartToolOutcome(new AgentOutput(message, matches.Select(product => product.ProductId).ToList(), question, null),
            Candidates: matches, PendingAddQuantity: pendingQuantity);
    }

    private Task<ToolResult> CallAsync(string name, IDictionary<string, object?>? args = null, string? verifiedId = null) =>
        dispatch(new FunctionCallContent(Guid.NewGuid().ToString("N"), name, args), verifiedId);

    private static CartToolOutcome Answer(string message) => new(new AgentOutput(message, [], null, null));

    private static CartToolOutcome UnknownAdd(int quantity) => new(
        new AgentOutput("Tengo anotada la cantidad. Decime de qué producto, por ejemplo «de este producto» seguido del nombre o del código.",
            [], "¿Qué producto querés agregar?", null), PendingAddQuantity: quantity);

    private static bool IsReference(string name) => name.ToLowerInvariant() is "ese" or "esa" or "este" or "esta";

    private static IReadOnlyList<ProductSummaryDto> MatchCartProduct(string name, CartDto? cart)
    {
        var lines = cart?.Lines.Where(line => line.Issue != ErrorCodes.ProductInactive).Select(line => line.Product).ToArray() ?? [];
        if (IsReference(name))
        {
            return lines;
        }

        var matches = lines.Where(product => product.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            product.Sku.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var exact = matches.Where(product => product.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            product.Sku.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return exact.Length > 0 ? exact : matches;
    }
}
