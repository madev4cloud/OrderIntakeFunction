using OrderIntake.Core.Domain;

namespace OrderIntake.Functions.Contracts;

/// <summary>Response body of <c>GET /api/orders/{orderId}</c>. Status is a string so the API is self-describing.</summary>
public sealed record OrderStatusResponse(
    Guid OrderId,
    string Status,
    string CustomerId,
    string Currency,
    DateTimeOffset? PlacedAtUtc,
    DateTimeOffset AcceptedAtUtc,
    IReadOnlyList<OrderStatusLine> Lines,
    decimal Subtotal,
    decimal Discount,
    decimal Total)
{
    public static OrderStatusResponse From(StoredOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);

        return new OrderStatusResponse(
            order.OrderId,
            order.Status.ToString(),
            order.CustomerId,
            order.Currency,
            order.PlacedAtUtc,
            order.AcceptedAtUtc,
            [.. order.Lines.Select(l => new OrderStatusLine(l.Sku, l.Quantity, l.UnitPrice, l.LineTotal))],
            order.Totals.Subtotal,
            order.Totals.Discount,
            order.Totals.Total);
    }
}

public sealed record OrderStatusLine(string Sku, int Quantity, decimal UnitPrice, decimal LineTotal);
