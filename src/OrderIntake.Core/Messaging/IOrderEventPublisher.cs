using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Messaging;

public interface IOrderEventPublisher
{
    /// <summary>
    /// Publishes the accepted-order event. Implementations must use the order id as the message id so that
    /// broker-side duplicate detection can drop a re-publish.
    /// </summary>
    Task PublishAcceptedAsync(StoredOrder order, string? correlationId, CancellationToken cancellationToken);
}
