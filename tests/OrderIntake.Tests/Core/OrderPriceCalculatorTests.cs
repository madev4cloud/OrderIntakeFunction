using OrderIntake.Core.Domain;
using OrderIntake.Core.Pricing;

namespace OrderIntake.Tests.Core;

public class OrderPriceCalculatorTests
{
    [Test]
    public void Sums_quantity_times_unit_price_without_discount()
    {
        var (lines, totals) = Calculate([("BRK-0042", 2), ("FLT-0107", 10)], ("BRK-0042", 24.99m), ("FLT-0107", 7.45m));

        Assert.That(lines.Select(l => l.LineTotal), Is.EqualTo(new[] { 49.98m, 74.50m }));
        Assert.That(totals, Is.EqualTo(new OrderTotals(124.48m, 0m, 124.48m)));
    }

    [Test]
    public void Exactly_one_thousand_gets_no_discount()
    {
        var (_, totals) = Calculate([("ENG-0001", 1)], ("ENG-0001", 1000.00m));

        Assert.That(totals, Is.EqualTo(new OrderTotals(1000.00m, 0m, 1000.00m)));
    }

    [Test]
    public void Just_over_one_thousand_gets_ten_percent_off()
    {
        // 1000.01 * 0.9 = 900.009 -> 900.01
        var (_, totals) = Calculate([("ENG-0001", 1)], ("ENG-0001", 1000.01m));

        Assert.That(totals, Is.EqualTo(new OrderTotals(1000.01m, 100.00m, 900.01m)));
    }

    [Test]
    public void Discounted_total_rounds_midpoint_away_from_zero()
    {
        // 1000.05 * 0.9 = 900.045 -> 900.05 (banker's rounding would give 900.04)
        var (_, totals) = Calculate([("ENG-0001", 1)], ("ENG-0001", 1000.05m));

        Assert.That(totals.Total, Is.EqualTo(900.05m));
        Assert.That(totals.Discount, Is.EqualTo(100.00m));
    }

    [Test]
    public void Line_total_rounds_midpoint_away_from_zero()
    {
        // 1 * 0.125 -> 0.13 (banker's rounding would give 0.12)
        var (lines, totals) = Calculate([("SPK-0300", 1)], ("SPK-0300", 0.125m));

        Assert.That(lines[0].LineTotal, Is.EqualTo(0.13m));
        Assert.That(totals.Total, Is.EqualTo(0.13m));
    }

    [Test]
    public void Subtotal_is_the_sum_of_rounded_lines()
    {
        // Each line is 3 * 3.335 = 10.005 -> 10.01; two lines -> 20.02 (not round(20.01) = 20.01).
        var (_, totals) = Calculate([("SPK-0300", 3), ("SPK-0300", 3)], ("SPK-0300", 3.335m));

        Assert.That(totals.Subtotal, Is.EqualTo(20.02m));
    }

    [Test]
    public void Discount_plus_total_always_equals_subtotal()
    {
        var (_, totals) = Calculate([("BRK-0042", 1000), ("SPK-0300", 7)], ("BRK-0042", 24.99m), ("SPK-0300", 3.335m));

        Assert.That(totals.Subtotal, Is.GreaterThan(OrderPriceCalculator.DiscountThreshold));
        Assert.That(totals.Subtotal - totals.Discount, Is.EqualTo(totals.Total));
        Assert.That(decimal.Round(totals.Total, 2), Is.EqualTo(totals.Total));
    }

    [Test]
    public void Throws_when_a_price_is_missing() =>
        Assert.That(() => Calculate([("BRK-0042", 1)]), Throws.InvalidOperationException);

    private static (IReadOnlyList<PricedLine> Lines, OrderTotals Totals) Calculate(
        (string Sku, int Quantity)[] lines,
        params (string Sku, decimal Price)[] prices)
    {
        var order = new Order(Guid.NewGuid(), "C-1", "GBP", null, [.. lines.Select(l => new OrderLine(l.Sku, l.Quantity))]);
        return OrderPriceCalculator.Calculate(order, prices.ToDictionary(p => p.Sku, p => p.Price));
    }
}
