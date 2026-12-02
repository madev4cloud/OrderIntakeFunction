using Azure.Messaging.ServiceBus;
using OrderIntake.Core.Contracts;
using OrderIntake.Core.Domain;
using OrderIntake.Core.Messaging;

namespace OrderIntake.Infrastructure.Messaging;

/// <summary>
/// Publishes to the <c>orders-accepted</c> topic. A <see cref="ServiceBusSender"/> is used instead of a
/// function output binding because the isolated-worker output binding cannot set <c>MessageId</c> (R6).
/// </summary>
public sealed class ServiceBusOrderEventPublisher(ServiceBusSender sender) : IOrderEventPublisher
{
    public const string EventSubject = "OrderAccepted";

    public Task PublishAcceptedAsync(StoredOrder order, string? correlationId, CancellationToken cancellationToken) =>
        sender.SendMessageAsync(CreateMessage(order, correlationId), cancellationToken);

    internal static ServiceBusMessage CreateMessage(StoredOrder order, string? correlationId)
    {
        ArgumentNullException.ThrowIfNull(order);

        var body = BinaryData.FromObjectAsJson(OrderAcceptedEvent.From(order), OrderMessageSerializer.Options);
        return new ServiceBusMessage(body)
        {
            // Topic duplicate detection keys on MessageId, which makes a re-publish of the same order a no-op.
            MessageId = order.OrderId.ToString("D"),
            CorrelationId = correlationId,
            ContentType = "application/json",
            Subject = EventSubject,
        };
    }
}
