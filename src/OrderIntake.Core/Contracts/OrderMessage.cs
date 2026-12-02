namespace OrderIntake.Core.Contracts;

/// <summary>
/// Inbound message on the <c>orders-inbound</c> queue, exactly as the web shop sends it.
/// Everything is nullable on purpose: this type describes untrusted input, and
/// <see cref="Validation.OrderValidator"/> turns it into a trusted <see cref="Domain.Order"/>.
/// </summary>
public sealed record OrderMessage
{
    public string? OrderId { get; init; }

    public string? CustomerId { get; init; }

    public string? Currency { get; init; }

    public DateTimeOffset? PlacedAtUtc { get; init; }

    public IReadOnlyList<OrderLineMessage?>? Lines { get; init; }
}

public sealed record OrderLineMessage
{
    public string? Sku { get; init; }

    public int? Quantity { get; init; }
}
