using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OrderIntake.Core;
using OrderIntake.Functions.Functions;
using OrderIntake.Infrastructure;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

// The Application Insights SDK only forwards Warning+ by default; we want our Information logs too.
builder.Logging.Services.Configure<LoggerFilterOptions>(options =>
{
    var defaultRule = options.Rules.FirstOrDefault(rule =>
        rule.ProviderName == "Microsoft.Extensions.Logging.ApplicationInsights.ApplicationInsightsLoggerProvider");
    if (defaultRule is not null)
    {
        options.Rules.Remove(defaultRule);
    }
});

builder.Services
    .AddOrderIntakeCore()
    .AddOrderIntakeInfrastructure(builder.Configuration);

builder.Services
    .AddOptions<ProcessOrderOptions>()
    .BindConfiguration(ProcessOrderOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

await builder.Build().RunAsync().ConfigureAwait(false);
