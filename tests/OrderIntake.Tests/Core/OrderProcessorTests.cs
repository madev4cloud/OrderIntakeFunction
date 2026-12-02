using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OrderIntake.Core;
using OrderIntake.Core.Domain;
using OrderIntake.Core.Messaging;
using OrderIntake.Core.Persistence;
using OrderIntake.Core.Pricing;
using OrderIntake.Core.Processing;
using OrderIntake.Infrastructure.Persistence;
using OrderIntake.Tests.TestDoubles;

namespace OrderIntake.Tests.Core;

public class OrderProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 9, 15, 0, TimeSpan.Zero);

    private Mock<IPricingClient> _pricing = null!;
    private Mock<IOrderEventPublisher> _publisher = null!;
    private InMemoryOrderRepository _repository = null!;
    private OrderProcessor _processor = null!;

    [SetUp]
    public void SetUp()
    {
        _pricing = new Mock<IPricingClient>(MockBehavior.Strict);
        SetPrice("BRK-0042", 24.99m);
        SetPrice("FLT-0107", 7.45m);

        _publisher = new Mock<IOrderEventPublisher>();
        _repository = new InMemoryOrderRepository();
        _processor = CreateProcessor(_repository);
    }

    [Test]
    public async Task Valid_order_is_priced_stored_and_published_once()
    {
        var outcome = await _processor.ProcessAsync(TestData.ValidMessage(), "corr-1", CancellationToken.None);

        var accepted = outcome as ProcessingOutcome.Accepted;
        Assert.That(accepted, Is.Not.Null);

        var stored = await _repository.GetAsync(TestData.OrderId, CancellationToken.None);
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Status, Is.EqualTo(OrderStatus.Accepted));
            Assert.That(stored.Totals, Is.EqualTo(new OrderTotals(124.48m, 0m, 124.48m)));
            Assert.That(stored.AcceptedAtUtc, Is.EqualTo(Now));
            Assert.That(stored.PublishedAtUtc, Is.EqualTo(Now));
        });

        _publisher.Verify(
            p => p.PublishAcceptedAsync(It.Is<StoredOrder>(o => o.OrderId == TestData.OrderId), "corr-1", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task Invalid_order_is_rejected_without_calling_dependencies()
    {
        var outcome = await _processor.ProcessAsync(TestData.ValidMessage() with { Currency = "pounds" }, null, CancellationToken.None);

        Assert.That(outcome, Is.InstanceOf<ProcessingOutcome.Rejected>());
        Assert.That(((ProcessingOutcome.Rejected)outcome).Reason, Is.EqualTo(RejectionReasons.ValidationFailed));
        _pricing.Verify(p => p.GetPriceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStoredOrPublished();
    }

    [Test]
    public async Task Unknown_sku_is_rejected_and_nothing_is_stored()
    {
        _pricing.Setup(p => p.GetPriceAsync("FLT-0107", It.IsAny<CancellationToken>()))
            .ReturnsAsync(PriceLookupResult.UnknownSku("FLT-0107"));

        var outcome = await _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None);

        var rejected = outcome as ProcessingOutcome.Rejected;
        Assert.That(rejected?.Reason, Is.EqualTo(RejectionReasons.UnknownSku));
        Assert.That(rejected!.Description, Does.Contain("FLT-0107").And.Not.Contain("BRK-0042"));
        AssertNothingStoredOrPublished();
    }

    [Test]
    public void Transient_pricing_failure_propagates_and_nothing_is_stored()
    {
        _pricing.Setup(p => p.GetPriceAsync("FLT-0107", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TransientDependencyException("503"));

        Assert.That(
            () => _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None),
            Throws.TypeOf<TransientDependencyException>());
        AssertNothingStoredOrPublished();
    }

    [Test]
    public async Task Duplicate_sku_lines_are_priced_once()
    {
        var message = TestData.ValidMessage().WithLines(("BRK-0042", 1), ("BRK-0042", 2), ("FLT-0107", 1));

        await _processor.ProcessAsync(message, null, CancellationToken.None);

        _pricing.Verify(p => p.GetPriceAsync("BRK-0042", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task Processing_the_same_order_twice_creates_one_record_and_one_event()
    {
        await _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None);
        var second = await _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None);

        Assert.That(second, Is.EqualTo(new ProcessingOutcome.AlreadyProcessed(TestData.OrderId, Republished: false)));
        _pricing.Verify(p => p.GetPriceAsync("BRK-0042", It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Verify(
            p => p.PublishAcceptedAsync(It.IsAny<StoredOrder>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task Redelivery_after_a_failed_publish_publishes_the_stored_order()
    {
        _publisher.SetupSequence(p => p.PublishAcceptedAsync(It.IsAny<StoredOrder>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Service Bus unavailable"))
            .Returns(Task.CompletedTask);

        Assert.That(
            () => _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None),
            Throws.InvalidOperationException);
        var afterFailure = await _repository.GetAsync(TestData.OrderId, CancellationToken.None);
        Assert.That(afterFailure?.PublishedAtUtc, Is.Null, "the order is stored but not yet announced");

        var retry = await _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None);

        Assert.That(retry, Is.EqualTo(new ProcessingOutcome.AlreadyProcessed(TestData.OrderId, Republished: true)));
        var afterRetry = await _repository.GetAsync(TestData.OrderId, CancellationToken.None);
        Assert.That(afterRetry?.PublishedAtUtc, Is.EqualTo(Now));
    }

    [Test]
    public async Task Losing_the_create_race_acknowledges_without_publishing()
    {
        var repository = new Mock<IOrderRepository>();
        repository.Setup(r => r.GetAsync(TestData.OrderId, It.IsAny<CancellationToken>())).ReturnsAsync((StoredOrder?)null);
        repository.Setup(r => r.TryCreateAsync(It.IsAny<StoredOrder>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var outcome = await CreateProcessor(repository.Object).ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None);

        Assert.That(outcome, Is.EqualTo(new ProcessingOutcome.AlreadyProcessed(TestData.OrderId, Republished: false)));
        _publisher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Two_instances_processing_the_same_order_concurrently_create_one_record_and_one_event()
    {
        // Hold both runs inside the pricing call, so both have already seen "no existing order" before either inserts.
        using var bothArePricing = new CountdownEvent(2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pricing.Setup(p => p.GetPriceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string sku, CancellationToken _) =>
            {
                if (sku == "BRK-0042")
                {
                    bothArePricing.Signal();
                }

                await release.Task;
                return PriceLookupResult.Found(sku, 1m);
            });

        var first = Task.Run(() => _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None));
        var second = Task.Run(() => _processor.ProcessAsync(TestData.ValidMessage(), null, CancellationToken.None));
        Assert.That(bothArePricing.Wait(TimeSpan.FromSeconds(5)), Is.True);
        release.SetResult();
        var outcomes = await Task.WhenAll(first, second);

        Assert.That(outcomes.OfType<ProcessingOutcome.Accepted>().Count(), Is.EqualTo(1));
        Assert.That(outcomes.OfType<ProcessingOutcome.AlreadyProcessed>().Count(), Is.EqualTo(1));
        _publisher.Verify(
            p => p.PublishAcceptedAsync(It.IsAny<StoredOrder>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private OrderProcessor CreateProcessor(IOrderRepository repository) =>
        new(_pricing.Object, repository, _publisher.Object, new FakeTimeProvider(Now), NullLogger<OrderProcessor>.Instance);

    private void SetPrice(string sku, decimal price) =>
        _pricing.Setup(p => p.GetPriceAsync(sku, It.IsAny<CancellationToken>())).ReturnsAsync(PriceLookupResult.Found(sku, price));

    private void AssertNothingStoredOrPublished()
    {
        Assert.That(_repository.GetAsync(TestData.OrderId, CancellationToken.None).Result, Is.Null);
        _publisher.VerifyNoOtherCalls();
    }
}
