namespace OrderIntake.Core.Pricing;

/// <summary>
/// Abstraction over the Pricing API (<c>GET /prices/{sku}</c>).
/// </summary>
/// <remarks>
/// Contract for implementations:
/// <list type="bullet">
/// <item>Known SKU: <see cref="PriceLookupResult.Found"/>.</item>
/// <item>404 / unknown SKU: <see cref="PriceLookupResult.UnknownSku"/> (a business outcome, not an exception).</item>
/// <item>429, 5xx, timeouts, network errors: throw <see cref="TransientDependencyException"/>.</item>
/// </list>
/// </remarks>
public interface IPricingClient
{
    Task<PriceLookupResult> GetPriceAsync(string sku, CancellationToken cancellationToken);
}

public sealed record PriceLookupResult
{
    private PriceLookupResult(string sku, decimal? unitPrice)
    {
        Sku = sku;
        UnitPrice = unitPrice;
    }

    public string Sku { get; }

    public decimal? UnitPrice { get; }

    public bool IsFound => UnitPrice.HasValue;

    public static PriceLookupResult Found(string sku, decimal unitPrice)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(unitPrice);
        return new(sku, unitPrice);
    }

    public static PriceLookupResult UnknownSku(string sku) => new(sku, null);
}
