using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Persistence;

/// <summary>
/// Order store (Cosmos DB in production, keyed and partitioned by <c>orderId</c>).
/// </summary>
public interface IOrderRepository
{
    Task<StoredOrder?> GetAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts the order only if no order with the same id exists (Cosmos <c>CreateItemAsync</c>, 409 on conflict).
    /// This is the concurrency guard: when two instances race, exactly one gets <c>true</c>.
    /// </summary>
    Task<bool> TryCreateAsync(StoredOrder order, CancellationToken cancellationToken);

    Task MarkPublishedAsync(Guid orderId, DateTimeOffset publishedAtUtc, CancellationToken cancellationToken);
}
