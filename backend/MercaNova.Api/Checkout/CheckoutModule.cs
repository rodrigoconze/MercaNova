using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MercaNova.Api.Checkout;

public static class CheckoutModule
{
    public static IServiceCollection AddCheckoutModule(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<CheckoutService>();
        services.AddScoped<OrderService>();
        return services;
    }
}
