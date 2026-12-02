using OrderIntake.Core.Contracts;

namespace OrderIntake.Core.Processing;

public interface IOrderProcessor
{
    /// <summary>
    /// Validates, prices, stores and publishes an order. Business failures are returned as
    /// <see cref="ProcessingOutcome.Rejected"/>; transient and unexpected failures are thrown.
    /// </summary>
    Task<ProcessingOutcome> ProcessAsync(OrderMessage message, string? correlationId, CancellationToken cancellationToken);
}
