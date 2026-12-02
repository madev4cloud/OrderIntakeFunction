using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using OrderIntake.Core;
using OrderIntake.Core.Messaging;
using OrderIntake.Core.Persistence;
using OrderIntake.Core.Pricing;
using OrderIntake.Infrastructure.Messaging;
using OrderIntake.Infrastructure.Persistence;
using OrderIntake.Infrastructure.Pricing;

namespace OrderIntake.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddOrderIntakeInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddPricing(configuration);

        // Swap for a Cosmos DB implementation in production (see README).
        services.AddSingleton<IOrderRepository, InMemoryOrderRepository>();

        // ServiceBusClient/Sender are thread-safe and expensive to create: one per process.
        services.AddSingleton(_ => ServiceBusClientFactory.Create(configuration.GetSection(ServiceBusClientFactory.SectionName)));
        services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>().CreateSender(EntityNames.OrdersAcceptedTopic));
        services.AddSingleton<IOrderEventPublisher, ServiceBusOrderEventPublisher>();

        return services;
    }

    private static void AddPricing(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(PricingOptions.SectionName);

        services.AddOptions<PricingOptions>()
            .Bind(section)
            .ValidateDataAnnotations()
            .Validate(o => o.UseStub || o.BaseUrl is { IsAbsoluteUri: true }, "Pricing:BaseUrl must be an absolute URL when Pricing:UseStub is false.")
            .ValidateOnStart();

        if (section.GetValue<bool>(nameof(PricingOptions.UseStub)))
        {
            services.AddSingleton<IPricingClient, StubPricingClient>();
            return;
        }

        services
            .AddHttpClient<IPricingClient, HttpPricingClient>((sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<PricingOptions>>().Value;
                http.BaseAddress = EnsureTrailingSlash(options.BaseUrl!);

                // Timeouts are owned by the resilience pipeline below.
                http.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddStandardResilienceHandler()
            .Configure((HttpStandardResilienceOptions resilience, IServiceProvider sp) =>
            {
                var options = sp.GetRequiredService<IOptions<PricingOptions>>().Value;

                // Retries 408/429/5xx/HttpRequestException/attempt timeouts with exponential backoff + jitter,
                // and honours Retry-After on 429/503.
                resilience.Retry.MaxRetryAttempts = options.MaxRetryAttempts;
                resilience.Retry.Delay = options.RetryBaseDelay;
                resilience.AttemptTimeout.Timeout = options.AttemptTimeout;
                resilience.TotalRequestTimeout.Timeout = options.TotalTimeout;
                resilience.CircuitBreaker.SamplingDuration = options.AttemptTimeout * 2 > TimeSpan.FromSeconds(30)
                    ? options.AttemptTimeout * 2
                    : TimeSpan.FromSeconds(30);
            });
    }

    private static Uri EnsureTrailingSlash(Uri baseUrl) =>
        baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
}
