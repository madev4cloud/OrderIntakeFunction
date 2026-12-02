using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OrderIntake.Core;
using OrderIntake.Core.Pricing;
using Polly;

namespace OrderIntake.Infrastructure.Pricing;

/// <summary>
/// Typed client for <c>GET /prices/{sku}</c>. Short in-process retries (429/5xx/timeouts, honouring
/// <c>Retry-After</c>) are done by the resilience handler registered in DI; this class only maps the final
/// result onto the <see cref="IPricingClient"/> contract.
/// </summary>
public sealed partial class HttpPricingClient(HttpClient httpClient, ILogger<HttpPricingClient> logger) : IPricingClient
{
    public async Task<PriceLookupResult> GetPriceAsync(string sku, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);

        HttpResponseMessage response;
        try
        {
            response = await httpClient
                .GetAsync(new Uri($"prices/{Uri.EscapeDataString(sku)}", UriKind.Relative), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw Transient(sku, "network error", ex);
        }
        catch (ExecutionRejectedException ex)
        {
            // Polly: timeout, open circuit or rate-limiter rejection after the in-process retries.
            throw Transient(sku, ex.GetType().Name, ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout surfaces as a cancellation that the caller did not ask for.
            throw Transient(sku, "timeout", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return PriceLookupResult.UnknownSku(sku);
            }

            if (IsTransient(response.StatusCode))
            {
                throw Transient(sku, $"HTTP {(int)response.StatusCode}", innerException: null);
            }

            if (!response.IsSuccessStatusCode)
            {
                // 400/401/403 etc. are not "unknown SKU" and not throttling: most likely configuration or a
                // contract change. Not retried in-process, but left to Service Bus redelivery and then the DLQ.
                throw new PricingApiException(
                    $"Pricing API returned HTTP {(int)response.StatusCode} for SKU '{sku}'.");
            }

            var price = await ReadPriceAsync(response, sku, cancellationToken).ConfigureAwait(false);
            return PriceLookupResult.Found(sku, price);
        }
    }

    internal static bool IsTransient(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)statusCode >= 500;

    private static async Task<decimal> ReadPriceAsync(HttpResponseMessage response, string sku, CancellationToken cancellationToken)
    {
        PriceResponse? body;
        try
        {
            body = await response.Content
                .ReadFromJsonAsync<PriceResponse>(PricingJson.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new PricingApiException($"Pricing API returned an unreadable body for SKU '{sku}'.", ex);
        }

        if (body?.UnitPrice is not { } unitPrice || unitPrice < 0)
        {
            throw new PricingApiException($"Pricing API returned no valid unitPrice for SKU '{sku}'.");
        }

        return unitPrice;
    }

    private TransientDependencyException Transient(string sku, string cause, Exception? innerException)
    {
        LogTransientFailure(sku, cause);
        return new TransientDependencyException($"Pricing API failed transiently for SKU '{sku}': {cause}.", innerException);
    }

    [LoggerMessage(EventId = 2000, Level = LogLevel.Warning,
        Message = "Pricing API lookup for {Sku} failed transiently after in-process retries: {Cause}")]
    private partial void LogTransientFailure(string sku, string cause);

    private sealed record PriceResponse(string? Sku, decimal? UnitPrice);
}

internal static class PricingJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
