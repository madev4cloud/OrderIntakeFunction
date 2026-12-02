using System.Collections.Concurrent;
using OrderIntake.Core.Domain;
using OrderIntake.Core.Persistence;

namespace OrderIntake.Infrastructure.Persistence;

/// <summary>
/// Process-local stand-in for the Cosmos DB container. <see cref="ConcurrentDictionary{TKey,TValue}.TryAdd"/>
/// gives the same "create only if absent" semantics as Cosmos <c>CreateItemAsync</c> returning 409.
/// Data is lost on restart and not shared between instances; see README.
/// </summary>
public sealed class InMemoryOrderRepository : IOrderRepository
{
    private readonly ConcurrentDictionary<Guid, StoredOrder> _orders = new();

    public Task<StoredOrder?> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_orders.GetValueOrDefault(orderId));
    }

    public Task<bool> TryCreateAsync(StoredOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_orders.TryAdd(order.OrderId, order));
    }

    public Task MarkPublishedAsync(Guid orderId, DateTimeOffset publishedAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Compare-and-swap loop: the equivalent of a Cosmos patch guarded by the item's ETag.
        while (true)
        {
            if (!_orders.TryGetValue(orderId, out var current))
            {
                throw new InvalidOperationException($"Order {orderId} cannot be marked as published because it does not exist.");
            }

            if (current.PublishedAtUtc is not null
                || _orders.TryUpdate(orderId, current with { PublishedAtUtc = publishedAtUtc }, current))
            {
                return Task.CompletedTask;
            }
        }
    }
}
