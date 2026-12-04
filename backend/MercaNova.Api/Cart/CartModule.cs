using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MercaNova.Api.Cart;

public static class CartModule
{
    public static IServiceCollection AddCartModule(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<CartReader>();
        services.AddScoped<CartService>();
        return services;
    }
}
