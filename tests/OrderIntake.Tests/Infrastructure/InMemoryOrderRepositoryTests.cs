using OrderIntake.Infrastructure.Persistence;
using OrderIntake.Tests.TestDoubles;

namespace OrderIntake.Tests.Infrastructure;

public class InMemoryOrderRepositoryTests
{
    [Test]
    public async Task Concurrent_creates_of_the_same_order_have_exactly_one_winner()
    {
        var repository = new InMemoryOrderRepository();

        var results = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => repository.TryCreateAsync(TestData.StoredOrder(), CancellationToken.None))));

        Assert.That(results.Count(created => created), Is.EqualTo(1));
    }

    [Test]
    public async Task Mark_published_keeps_the_first_timestamp()
    {
        var repository = new InMemoryOrderRepository();
        await repository.TryCreateAsync(TestData.StoredOrder(), CancellationToken.None);
        var first = new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

        await repository.MarkPublishedAsync(TestData.OrderId, first, CancellationToken.None);
        await repository.MarkPublishedAsync(TestData.OrderId, first.AddMinutes(5), CancellationToken.None);

        var stored = await repository.GetAsync(TestData.OrderId, CancellationToken.None);
        Assert.That(stored?.PublishedAtUtc, Is.EqualTo(first));
    }

    [Test]
    public void Mark_published_for_a_missing_order_throws() =>
        Assert.That(
            () => new InMemoryOrderRepository().MarkPublishedAsync(Guid.NewGuid(), DateTimeOffset.UtcNow, CancellationToken.None),
            Throws.InvalidOperationException);
}
