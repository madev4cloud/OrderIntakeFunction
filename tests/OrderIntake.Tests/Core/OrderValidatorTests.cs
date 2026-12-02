using OrderIntake.Core.Contracts;
using OrderIntake.Core.Validation;
using OrderIntake.Tests.TestDoubles;

namespace OrderIntake.Tests.Core;

public class OrderValidatorTests
{
    [Test]
    public void Valid_message_maps_to_domain_order()
    {
        var result = OrderValidator.Validate(TestData.ValidMessage());

        Assert.That(result.IsValid, Is.True, string.Join(" ", result.Errors));
        Assert.That(result.Order!.OrderId, Is.EqualTo(TestData.OrderId));
        Assert.That(result.Order.Lines.Select(l => (l.Sku, l.Quantity)), Is.EqualTo(new[] { ("BRK-0042", 2), ("FLT-0107", 10) }));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not-a-guid")]
    [TestCase("3f2a6c1e-5b7d-4e8a-9c21")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public void Rejects_invalid_order_id(string? orderId) =>
        AssertSingleError(TestData.ValidMessage() with { OrderId = orderId }, "orderId");

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Rejects_empty_customer_id(string? customerId) =>
        AssertSingleError(TestData.ValidMessage() with { CustomerId = customerId }, "customerId");

    [TestCase(null)]
    [TestCase("GB")]
    [TestCase("GBPX")]
    [TestCase("gbp")]
    [TestCase("G1P")]
    [TestCase(" GBP")]
    [TestCase("GBP\n")]
    public void Rejects_invalid_currency(string? currency) =>
        AssertSingleError(TestData.ValidMessage() with { Currency = currency }, "currency");

    [TestCase(1)]
    [TestCase(50)]
    public void Accepts_line_count_at_bounds(int count)
    {
        var message = TestData.ValidMessage().WithLines([.. Enumerable.Repeat<(string?, int?)>(("BRK-0042", 1), count)]);

        Assert.That(OrderValidator.Validate(message).IsValid, Is.True);
    }

    [TestCase(0)]
    [TestCase(51)]
    public void Rejects_line_count_outside_bounds(int count) =>
        AssertSingleError(
            TestData.ValidMessage().WithLines([.. Enumerable.Repeat<(string?, int?)>(("BRK-0042", 1), count)]),
            "lines must contain between 1 and 50");

    [Test]
    public void Rejects_missing_lines() =>
        AssertSingleError(TestData.ValidMessage() with { Lines = null }, "lines must contain");

    [Test]
    public void Rejects_null_line() =>
        AssertSingleError(TestData.ValidMessage() with { Lines = [null] }, "lines[0] must not be null");

    [TestCase("BRK-0042")]
    [TestCase("ZZZ-9999")]
    [TestCase("AAA-0000")]
    public void Accepts_valid_sku(string sku) =>
        Assert.That(OrderValidator.Validate(TestData.ValidMessage().WithLines((sku, 1))).IsValid, Is.True);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("brk-0042")]
    [TestCase("BR-0042")]
    [TestCase("BRKK-0042")]
    [TestCase("BRK-042")]
    [TestCase("BRK-00421")]
    [TestCase("BRK0042")]
    [TestCase("BRK_0042")]
    [TestCase(" BRK-0042")]
    [TestCase("BRK-0042\n")]
    [TestCase("BRK-\u0660\u0661\u0662\u0663")] // Arabic-Indic digits match \d but not [0-9]
    public void Rejects_invalid_sku(string? sku) =>
        AssertSingleError(TestData.ValidMessage().WithLines((sku, 1)), "lines[0].sku");

    [TestCase(1)]
    [TestCase(1000)]
    public void Accepts_quantity_at_bounds(int quantity) =>
        Assert.That(OrderValidator.Validate(TestData.ValidMessage().WithLines(("BRK-0042", quantity))).IsValid, Is.True);

    [TestCase(null)]
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(1001)]
    public void Rejects_quantity_outside_bounds(int? quantity) =>
        AssertSingleError(TestData.ValidMessage().WithLines(("BRK-0042", quantity)), "lines[0].quantity");

    [Test]
    public void Reports_every_problem_at_once()
    {
        var message = TestData.ValidMessage().WithLines(("bad", 0), ("BRK-0042", 5)) with
        {
            OrderId = "nope",
            Currency = "gb",
        };

        var result = OrderValidator.Validate(message);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Errors, Has.Count.EqualTo(4));
    }

    private static void AssertSingleError(OrderMessage message, string expectedFragment)
    {
        var result = OrderValidator.Validate(message);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Errors, Has.Count.EqualTo(1));
        Assert.That(result.Errors[0], Does.Contain(expectedFragment));
    }
}
