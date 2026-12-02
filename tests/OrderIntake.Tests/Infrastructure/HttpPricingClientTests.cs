using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrderIntake.Core;
using OrderIntake.Core.Pricing;
using OrderIntake.Infrastructure;
using OrderIntake.Infrastructure.Pricing;
using OrderIntake.Tests.TestDoubles;
using Polly.Timeout;

namespace OrderIntake.Tests.Infrastructure;

public class HttpPricingClientTests
{
    private FakeHttpMessageHandler _handler = null!;
    private HttpClient _httpClient = null!;
    private HttpPricingClient _client = null!;

    [SetUp]
    public void SetUp()
    {
        _handler = new FakeHttpMessageHandler();
        _httpClient = new HttpClient(_handler) { BaseAddress = new Uri("https://pricing.test/api/") };
        _client = new HttpPricingClient(_httpClient, NullLogger<HttpPricingClient>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _httpClient.Dispose();
        _handler.Dispose();
    }

    [Test]
    public async Task Ok_returns_the_unit_price()
    {
        _handler.Respond(HttpStatusCode.OK, """{ "sku": "BRK-0042", "unitPrice": 24.99 }""");

        var result = await _client.GetPriceAsync("BRK-0042", CancellationToken.None);

        Assert.That(result, Is.EqualTo(PriceLookupResult.Found("BRK-0042", 24.99m)));
        Assert.That(_handler.Requests.Single().RequestUri, Is.EqualTo(new Uri("https://pricing.test/api/prices/BRK-0042")));
    }

    [Test]
    public async Task Not_found_means_unknown_sku()
    {
        _handler.Respond(HttpStatusCode.NotFound);

        var result = await _client.GetPriceAsync("BRK-0042", CancellationToken.None);

        Assert.That(result.IsFound, Is.False);
    }

    [TestCase(HttpStatusCode.TooManyRequests)]
    [TestCase(HttpStatusCode.RequestTimeout)]
    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.BadGateway)]
    [TestCase(HttpStatusCode.ServiceUnavailable)]
    public void Throttling_and_server_errors_are_transient(HttpStatusCode statusCode)
    {
        _handler.Respond(statusCode);

        Assert.That(() => _client.GetPriceAsync("BRK-0042", CancellationToken.None), Throws.TypeOf<TransientDependencyException>());
    }

    [Test]
    public void Network_failure_is_transient()
    {
        _handler.Respond((_, _) => throw new HttpRequestException("connection refused"));

        Assert.That(() => _client.GetPriceAsync("BRK-0042", CancellationToken.None), Throws.TypeOf<TransientDependencyException>());
    }

    [Test]
    public void Resilience_pipeline_timeout_is_transient()
    {
        _handler.Respond((_, _) => throw new TimeoutRejectedException());

        Assert.That(() => _client.GetPriceAsync("BRK-0042", CancellationToken.None), Throws.TypeOf<TransientDependencyException>());
    }

    [Test]
    public void HttpClient_timeout_is_transient()
    {
        _handler.Respond((_, _) => throw new TaskCanceledException("timed out", new TimeoutException()));

        Assert.That(() => _client.GetPriceAsync("BRK-0042", CancellationToken.None), Throws.TypeOf<TransientDependencyException>());
    }

    [Test]
    public void Caller_cancellation_is_not_reported_as_transient()
    {
        using var cts = new CancellationTokenSource();
        _handler.Respond(async (_, token) =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        Assert.That(() => _client.GetPriceAsync("BRK-0042", cts.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    [TestCase(HttpStatusCode.BadRequest)]
    [TestCase(HttpStatusCode.Unauthorized)]
    [TestCase(HttpStatusCode.Forbidden)]
    public void Other_client_errors_are_neither_unknown_sku_nor_transient(HttpStatusCode statusCode)
    {
        _handler.Respond(statusCode);

        Assert.That(() => _client.GetPriceAsync("BRK-0042", CancellationToken.None), Throws.TypeOf<PricingApiException>());
    }

    [TestCase("""{ "sku": "BRK-0042" }""")]
    [TestCase("""{ "sku": "BRK-0042", "unitPrice": -1 }""")]
    [TestCase("not json")]
    public void Unusable_body_is_rejected(string json)
    {
        _handler.Respond(HttpStatusCode.OK, json);

        Assert.That(() => _client.GetPriceAsync("BRK-0042", CancellationToken.None), Throws.TypeOf<PricingApiException>());
    }

    [Test]
    public async Task Registered_client_retries_transient_responses_and_honours_retry_after()
    {
        _handler
            .Respond(HttpStatusCode.ServiceUnavailable)
            .Respond(HttpStatusCode.TooManyRequests, configure: r => r.Headers.RetryAfter = new(TimeSpan.FromMilliseconds(50)))
            .Respond(HttpStatusCode.OK, """{ "unitPrice": 7.45 }""");

        await using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Pricing:BaseUrl"] = "https://pricing.test/api",
            ["Pricing:MaxRetryAttempts"] = "2",
            ["Pricing:RetryBaseDelay"] = "00:00:00.010",
        });

        var result = await provider.GetRequiredService<IPricingClient>().GetPriceAsync("FLT-0107", CancellationToken.None);

        Assert.That(result, Is.EqualTo(PriceLookupResult.Found("FLT-0107", 7.45m)));
        Assert.That(_handler.Requests, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task Registered_client_gives_up_after_max_retries_with_a_transient_exception()
    {
        _handler
            .Respond(HttpStatusCode.ServiceUnavailable)
            .Respond(HttpStatusCode.ServiceUnavailable);

        await using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Pricing:BaseUrl"] = "https://pricing.test/api",
            ["Pricing:MaxRetryAttempts"] = "1",
            ["Pricing:RetryBaseDelay"] = "00:00:00.010",
        });

        Assert.That(
            () => provider.GetRequiredService<IPricingClient>().GetPriceAsync("FLT-0107", CancellationToken.None),
            Throws.TypeOf<TransientDependencyException>());
        Assert.That(_handler.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task Missing_base_url_fails_options_validation_when_not_using_the_stub()
    {
        await using var provider = BuildProvider(new Dictionary<string, string?> { ["Pricing:UseStub"] = "false" });

        Assert.That(
            () => provider.GetRequiredService<IOptions<PricingOptions>>().Value,
            Throws.TypeOf<OptionsValidationException>().With.Message.Contains("Pricing:BaseUrl"));
    }

    private ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddOrderIntakeInfrastructure(configuration);

        // Same name as the typed client, so this only swaps the primary handler under the resilience pipeline.
        services.AddHttpClient(nameof(IPricingClient)).ConfigurePrimaryHttpMessageHandler(() => _handler);
        return services.BuildServiceProvider();
    }
}
