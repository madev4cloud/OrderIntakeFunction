using System.Collections.Frozen;
using OrderIntake.Core;
using OrderIntake.Core.Pricing;

namespace OrderIntake.Infrastructure.Pricing;

/// <summary>
/// Deterministic in-process stand-in for the Pricing API, used for local runs.
/// <list type="bullet">
/// <item>SKUs in <see cref="Catalogue"/> return their price.</item>
/// <item>SKUs starting with <c>ERR-</c> throw <see cref="TransientDependencyException"/> (simulates 503) to demo retry and DLQ.</item>
/// <item>Anything else is unknown (simulates 404).</item>
/// </list>
/// </summary>
public sealed class StubPricingClient : IPricingClient
{
    public const string TransientFailurePrefix = "ERR-";

    public static FrozenDictionary<string, decimal> Catalogue { get; } = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["BRK-0042"] = 24.99m,
        ["FLT-0107"] = 7.45m,
        ["ENG-0001"] = 1249.00m,
        ["SPK-0300"] = 3.335m,
        ["WHL-0019"] = 89.50m,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public Task<PriceLookupResult> GetPriceAsync(string sku, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        cancellationToken.ThrowIfCancellationRequested();

        if (sku.StartsWith(TransientFailurePrefix, StringComparison.Ordinal))
        {
            throw new TransientDependencyException($"Stub Pricing API simulated HTTP 503 for SKU '{sku}'.");
        }

        return Task.FromResult(Catalogue.TryGetValue(sku, out var price)
            ? PriceLookupResult.Found(sku, price)
            : PriceLookupResult.UnknownSku(sku));
    }
}
