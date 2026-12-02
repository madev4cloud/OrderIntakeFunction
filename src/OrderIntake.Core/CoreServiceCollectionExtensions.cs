using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrderIntake.Core.Processing;

namespace OrderIntake.Core;

public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddOrderIntakeCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IOrderProcessor, OrderProcessor>();
        return services;
    }
}
