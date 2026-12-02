using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Contracts;

/// <summary>
/// Event published to the <c>orders-accepted</c> topic. Serialized as camelCase JSON.
/// </summary>
public sealed record OrderAcceptedEvent(
    Guid OrderId,
    string CustomerId,
    string Currency,
    DateTimeOffset? PlacedAtUtc,
    DateTimeOffset AcceptedAtUtc,
    IReadOnlyList<OrderAcceptedEventLine> Lines,
    decimal Subtotal,
    decimal Discount,
    decimal Total)
{
    public static OrderAcceptedEvent From(StoredOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);

        return new OrderAcceptedEvent(
            order.OrderId,
            order.CustomerId,
            order.Currency,
            order.PlacedAtUtc,
            order.AcceptedAtUtc,
            [.. order.Lines.Select(l => new OrderAcceptedEventLine(l.Sku, l.Quantity, l.UnitPrice, l.LineTotal))],
            order.Totals.Subtotal,
            order.Totals.Discount,
            order.Totals.Total);
    }
}

public sealed record OrderAcceptedEventLine(string Sku, int Quantity, decimal UnitPrice, decimal LineTotal);
