using MercaNova.Api.Common;

namespace MercaNova.Api.Cart;

public static class CartEndpoints
{
    /// <param name="api">Grupo /api con la sesión ya exigida (ver Program.cs).</param>
    public static RouteGroupBuilder MapCartEndpoints(this RouteGroupBuilder api)
    {
        var cart = api.MapGroup("/cart").WithTags("Cart");

        cart.MapGet("", async (Session session, CartService service, CancellationToken cancellationToken) =>
                Results.Ok(await service.GetCartAsync(session.Id, cancellationToken)))
            .WithName("GetCart");

        cart.MapDelete("", async (Session session, CartService service, CancellationToken cancellationToken) =>
                Results.Ok(await service.ClearAsync(session.Id, cancellationToken)))
            .WithName("ClearCart");

        cart.MapPost("/items", async (
                    Session session, AddCartItemRequest? request, CartService service, CancellationToken cancellationToken) =>
                (await service.AddItemAsync(session.Id, request, cancellationToken)).ToResult(Results.Ok))
            .WithName("AddCartItem");

        cart.MapPatch("/items/{productId}", async (
                    Session session, string productId, UpdateCartItemRequest? request, CartService service,
                    CancellationToken cancellationToken) =>
                (await service.UpdateItemAsync(session.Id, productId, request, cancellationToken)).ToResult(Results.Ok))
            .WithName("UpdateCartItem");

        cart.MapDelete("/items/{productId}", async (
                    Session session, string productId, CartService service, CancellationToken cancellationToken) =>
                (await service.RemoveItemAsync(session.Id, productId, cancellationToken)).ToResult(Results.Ok))
            .WithName("RemoveCartItem");

        return api;
    }
}
