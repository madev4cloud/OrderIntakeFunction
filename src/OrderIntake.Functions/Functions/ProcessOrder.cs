using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrderIntake.Core;
using OrderIntake.Core.Contracts;
using OrderIntake.Core.Processing;

namespace OrderIntake.Functions.Functions;

/// <summary>
/// R1/R7: consumes <c>orders-inbound</c> and settles each message explicitly.
/// <list type="bullet">
/// <item>Accepted or duplicate: complete.</item>
/// <item>Malformed, invalid, or unknown SKU: dead-letter immediately with a reason (no retry).</item>
/// <item>Transient/unexpected failure: rethrow; the host abandons the message, Service Bus redelivers it and
/// dead-letters it once MaxDeliveryCount is exceeded.</item>
/// </list>
/// </summary>
public sealed partial class ProcessOrder(
    IOrderProcessor processor,
    IOptions<ProcessOrderOptions> options,
    ILogger<ProcessOrder> logger)
{
    // Service Bus limits the size of message headers; keep the DLQ description readable and bounded.
    internal const int MaxDeadLetterDescriptionLength = 1024;

    [Function(nameof(ProcessOrder))]
    public async Task RunAsync(
        [ServiceBusTrigger(EntityNames.OrdersInboundQueue, Connection = "ServiceBus", AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(messageActions);

        using var messageScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["MessageId"] = message.MessageId,
            ["CorrelationId"] = message.CorrelationId,
            ["DeliveryCount"] = message.DeliveryCount,
        });

        if (!OrderMessageSerializer.TryDeserialize(message.Body.ToMemory().Span, out var order, out var error))
        {
            await DeadLetterAsync(message, messageActions, orderId: null, RejectionReasons.MalformedMessage, error, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        using var orderScope = logger.BeginScope(new Dictionary<string, object?> { ["OrderId"] = order.OrderId });
        LogReceived(order.OrderId, message.MessageId, message.DeliveryCount);

        ProcessingOutcome outcome;
        try
        {
            outcome = await processor
                .ProcessAsync(order, message.CorrelationId ?? message.MessageId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailure(ex, order.OrderId, message.MessageId, message.DeliveryCount);
            throw;
        }

        switch (outcome)
        {
            case ProcessingOutcome.Accepted or ProcessingOutcome.AlreadyProcessed:
                await messageActions.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);
                LogCompleted(order.OrderId, message.MessageId, outcome.GetType().Name);
                break;

            case ProcessingOutcome.Rejected rejected:
                await DeadLetterAsync(message, messageActions, order.OrderId, rejected.Reason, rejected.Description, cancellationToken)
                    .ConfigureAwait(false);
                break;

            default:
                throw new InvalidOperationException($"Unhandled processing outcome '{outcome.GetType().Name}'.");
        }
    }

    private async Task DeadLetterAsync(
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        string? orderId,
        string reason,
        string description,
        CancellationToken cancellationToken)
    {
        var boundedDescription = description.Length <= MaxDeadLetterDescriptionLength
            ? description
            : description[..(MaxDeadLetterDescriptionLength - 1)] + "…";

        LogDeadLettering(orderId, message.MessageId, reason, boundedDescription);

        await messageActions
            .DeadLetterMessageAsync(
                message,
                deadLetterReason: reason,
                deadLetterErrorDescription: boundedDescription,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    private void LogFailure(Exception exception, string? orderId, string messageId, int deliveryCount)
    {
        var maxDeliveryCount = options.Value.MaxDeliveryCount;
        if (deliveryCount >= maxDeliveryCount)
        {
            LogFinalAttemptFailed(exception, orderId, messageId, deliveryCount, maxDeliveryCount);
        }
        else
        {
            LogAttemptFailed(exception, orderId, messageId, deliveryCount, maxDeliveryCount);
        }
    }

    [LoggerMessage(EventId = 3000, Level = LogLevel.Information,
        Message = "Received order {OrderId} (message {MessageId}, delivery {DeliveryCount})")]
    private partial void LogReceived(string? orderId, string messageId, int deliveryCount);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information,
        Message = "Completed message {MessageId} for order {OrderId}: {Outcome}")]
    private partial void LogCompleted(string? orderId, string messageId, string outcome);

    [LoggerMessage(EventId = 3100, Level = LogLevel.Warning,
        Message = "Dead-lettering message {MessageId} for order {OrderId}. Reason: {DeadLetterReason}. {DeadLetterDescription}")]
    private partial void LogDeadLettering(string? orderId, string messageId, string deadLetterReason, string deadLetterDescription);

    [LoggerMessage(EventId = 3200, Level = LogLevel.Warning,
        Message = "Processing order {OrderId} (message {MessageId}) failed on delivery {DeliveryCount} of {MaxDeliveryCount}; Service Bus will redeliver")]
    private partial void LogAttemptFailed(Exception exception, string? orderId, string messageId, int deliveryCount, int maxDeliveryCount);

    [LoggerMessage(EventId = 3201, Level = LogLevel.Error,
        Message = "Processing order {OrderId} (message {MessageId}) failed on final delivery {DeliveryCount} of {MaxDeliveryCount}; Service Bus will dead-letter it (MaxDeliveryCountExceeded)")]
    private partial void LogFinalAttemptFailed(Exception exception, string? orderId, string messageId, int deliveryCount, int maxDeliveryCount);
}
