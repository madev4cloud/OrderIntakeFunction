namespace OrderIntake.Core.Domain;

/// <summary>A validated order. Only <see cref="Validation.OrderValidator"/> creates these.</summary>
public sealed record Order(
    Guid OrderId,
    string CustomerId,
    string Currency,
    DateTimeOffset? PlacedAtUtc,
    IReadOnlyList<OrderLine> Lines);

public sealed record OrderLine(string Sku, int Quantity);

public sealed record PricedLine(string Sku, int Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record OrderTotals(decimal Subtotal, decimal Discount, decimal Total);

public enum OrderStatus
{
    Accepted,
}

/// <summary>
/// The persisted order. <see cref="PublishedAtUtc"/> is <c>null</c> until the accepted event has been sent,
/// which lets a redelivered message finish a half-completed run.
/// </summary>
public sealed record StoredOrder(
    Guid OrderId,
    string CustomerId,
    string Currency,
    DateTimeOffset? PlacedAtUtc,
    IReadOnlyList<PricedLine> Lines,
    OrderTotals Totals,
    OrderStatus Status,
    DateTimeOffset AcceptedAtUtc,
    DateTimeOffset? PublishedAtUtc);
