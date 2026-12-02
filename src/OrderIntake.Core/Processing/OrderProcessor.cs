using Microsoft.Extensions.Logging;
using OrderIntake.Core.Contracts;
using OrderIntake.Core.Domain;
using OrderIntake.Core.Messaging;
using OrderIntake.Core.Persistence;
using OrderIntake.Core.Pricing;
using OrderIntake.Core.Validation;

namespace OrderIntake.Core.Processing;

/// <summary>
/// Orchestrates R2–R6. Idempotency works in three layers:
/// <list type="number">
/// <item>An existing, published order is acknowledged without calling Pricing or publishing again.</item>
/// <item><see cref="IOrderRepository.TryCreateAsync"/> is a conditional insert, so racing instances create one record.</item>
/// <item>The event uses the order id as MessageId, so topic duplicate detection drops any re-publish.</item>
/// </list>
/// </summary>
public sealed partial class OrderProcessor(
    IPricingClient pricingClient,
    IOrderRepository repository,
    IOrderEventPublisher publisher,
    TimeProvider timeProvider,
    ILogger<OrderProcessor> logger) : IOrderProcessor
{
    // Bounded so a 50-line order does not fire 50 simultaneous requests at a rate-limited API.
    internal const int MaxConcurrentPriceLookups = 4;

    public async Task<ProcessingOutcome> ProcessAsync(
        OrderMessage message,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var validation = OrderValidator.Validate(message);
        if (!validation.IsValid)
        {
            return new ProcessingOutcome.Rejected(RejectionReasons.ValidationFailed, string.Join(" ", validation.Errors));
        }

        var order = validation.Order;

        var existing = await repository.GetAsync(order.OrderId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            var republished = await EnsurePublishedAsync(existing, correlationId, cancellationToken).ConfigureAwait(false);
            LogAlreadyProcessed(order.OrderId, republished);
            return new ProcessingOutcome.AlreadyProcessed(order.OrderId, republished);
        }

        var prices = await LookUpPricesAsync(order, cancellationToken).ConfigureAwait(false);
        var unknownSkus = prices.Where(p => !p.IsFound).Select(p => p.Sku).ToArray();
        if (unknownSkus.Length > 0)
        {
            return new ProcessingOutcome.Rejected(
                RejectionReasons.UnknownSku,
                $"Unknown SKU(s) according to the Pricing API: {string.Join(", ", unknownSkus)}.");
        }

        var (pricedLines, totals) = OrderPriceCalculator.Calculate(
            order,
            prices.ToDictionary(p => p.Sku, p => p.UnitPrice!.Value, StringComparer.Ordinal));

        var stored = new StoredOrder(
            order.OrderId,
            order.CustomerId,
            order.Currency,
            order.PlacedAtUtc,
            pricedLines,
            totals,
            OrderStatus.Accepted,
            AcceptedAtUtc: timeProvider.GetUtcNow(),
            PublishedAtUtc: null);

        if (!await repository.TryCreateAsync(stored, cancellationToken).ConfigureAwait(false))
        {
            // Another instance stored this order between our read and our insert. It owns publishing; if it
            // crashes first, its own redelivery (or any later duplicate) will publish via EnsurePublishedAsync.
            LogLostCreateRace(order.OrderId);
            return new ProcessingOutcome.AlreadyProcessed(order.OrderId, Republished: false);
        }

        var published = await PublishAsync(stored, correlationId, cancellationToken).ConfigureAwait(false);
        LogAccepted(order.OrderId, totals.Subtotal, totals.Discount, totals.Total, order.Currency);
        return new ProcessingOutcome.Accepted(published);
    }

    private async Task<bool> EnsurePublishedAsync(StoredOrder order, string? correlationId, CancellationToken cancellationToken)
    {
        if (order.PublishedAtUtc is not null)
        {
            return false;
        }

        // Stored but never announced: a previous attempt crashed between store and publish.
        LogRepublishing(order.OrderId);
        await PublishAsync(order, correlationId, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<StoredOrder> PublishAsync(StoredOrder order, string? correlationId, CancellationToken cancellationToken)
    {
        await publisher.PublishAcceptedAsync(order, correlationId, cancellationToken).ConfigureAwait(false);

        var publishedAtUtc = timeProvider.GetUtcNow();
        await repository.MarkPublishedAsync(order.OrderId, publishedAtUtc, cancellationToken).ConfigureAwait(false);
        return order with { PublishedAtUtc = publishedAtUtc };
    }

    private async Task<PriceLookupResult[]> LookUpPricesAsync(Order order, CancellationToken cancellationToken)
    {
        var skus = order.Lines.Select(l => l.Sku).Distinct(StringComparer.Ordinal).ToArray();

        using var throttle = new SemaphoreSlim(MaxConcurrentPriceLookups);
        var lookups = skus.Select(async sku =>
        {
            await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await pricingClient.GetPriceAsync(sku, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                throttle.Release();
            }
        });

        return await Task.WhenAll(lookups).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information,
        Message = "Order {OrderId} accepted. Subtotal {Subtotal}, discount {Discount}, total {Total} {Currency}")]
    private partial void LogAccepted(Guid orderId, decimal subtotal, decimal discount, decimal total, string currency);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Order {OrderId} was already processed; acknowledging duplicate. Republished: {Republished}")]
    private partial void LogAlreadyProcessed(Guid orderId, bool republished);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information,
        Message = "Order {OrderId} was stored concurrently by another instance; acknowledging duplicate")]
    private partial void LogLostCreateRace(Guid orderId);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Warning,
        Message = "Order {OrderId} was stored but not published by a previous attempt; publishing now")]
    private partial void LogRepublishing(Guid orderId);
}
