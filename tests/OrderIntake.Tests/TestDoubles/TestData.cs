using OrderIntake.Core.Contracts;
using OrderIntake.Core.Domain;

namespace OrderIntake.Tests.TestDoubles;

internal static class TestData
{
    public static readonly Guid OrderId = Guid.Parse("3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90");

    /// <summary>The sample message from the brief.</summary>
    public static OrderMessage ValidMessage() => new()
    {
        OrderId = OrderId.ToString(),
        CustomerId = "C-10482",
        Currency = "GBP",
        PlacedAtUtc = new DateTimeOffset(2026, 11, 2, 9, 14, 0, TimeSpan.Zero),
        Lines =
        [
            new OrderLineMessage { Sku = "BRK-0042", Quantity = 2 },
            new OrderLineMessage { Sku = "FLT-0107", Quantity = 10 },
        ],
    };

    public static OrderMessage WithLines(this OrderMessage message, params (string? Sku, int? Quantity)[] lines) =>
        message with { Lines = [.. lines.Select(l => new OrderLineMessage { Sku = l.Sku, Quantity = l.Quantity })] };

    public static StoredOrder StoredOrder(Guid? orderId = null, DateTimeOffset? publishedAtUtc = null) => new(
        orderId ?? OrderId,
        "C-10482",
        "GBP",
        new DateTimeOffset(2026, 11, 2, 9, 14, 0, TimeSpan.Zero),
        [new PricedLine("BRK-0042", 2, 24.99m, 49.98m), new PricedLine("FLT-0107", 10, 7.45m, 74.50m)],
        new OrderTotals(124.48m, 0m, 124.48m),
        OrderStatus.Accepted,
        new DateTimeOffset(2026, 11, 2, 9, 15, 0, TimeSpan.Zero),
        publishedAtUtc);
}
