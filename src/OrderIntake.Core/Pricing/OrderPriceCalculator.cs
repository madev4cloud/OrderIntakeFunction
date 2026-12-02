using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Pricing;

/// <summary>
/// R4: total = Σ quantity × unit price; orders over 1,000.00 get 10% off; amounts are rounded half-up
/// (away from zero) to 2 decimal places, using <see cref="decimal"/> throughout.
/// </summary>
/// <remarks>
/// Each line total is rounded, and the subtotal is the sum of the rounded lines, so the figures shown to a
/// customer always add up. The discount is derived as <c>subtotal - total</c> so that
/// <c>subtotal - discount == total</c> exactly.
/// </remarks>
public static class OrderPriceCalculator
{
    public const decimal DiscountThreshold = 1000.00m;
    public const decimal DiscountRate = 0.10m;

    public static (IReadOnlyList<PricedLine> Lines, OrderTotals Totals) Calculate(
        Order order,
        IReadOnlyDictionary<string, decimal> unitPrices)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(unitPrices);

        var lines = order.Lines
            .Select(line =>
            {
                if (!unitPrices.TryGetValue(line.Sku, out var unitPrice))
                {
                    throw new InvalidOperationException($"No unit price supplied for SKU '{line.Sku}'.");
                }

                return new PricedLine(line.Sku, line.Quantity, unitPrice, RoundMoney(line.Quantity * unitPrice));
            })
            .ToArray();

        var subtotal = lines.Sum(l => l.LineTotal);
        var total = subtotal > DiscountThreshold
            ? RoundMoney(subtotal * (1 - DiscountRate))
            : subtotal;

        return (lines, new OrderTotals(subtotal, subtotal - total, total));
    }

    public static decimal RoundMoney(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
