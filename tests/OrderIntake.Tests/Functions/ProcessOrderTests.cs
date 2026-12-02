using System.Text;
using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrderIntake.Core;
using OrderIntake.Core.Contracts;
using OrderIntake.Core.Processing;
using OrderIntake.Functions.Functions;
using OrderIntake.Tests.TestDoubles;

namespace OrderIntake.Tests.Functions;

public class ProcessOrderTests
{
    private const string ValidBody = """
        {
          "orderId": "3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90",
          "customerId": "C-10482",
          "currency": "GBP",
          "placedAtUtc": "2026-11-02T09:14:00Z",
          "lines": [ { "sku": "BRK-0042", "quantity": 2 }, { "sku": "FLT-0107", "quantity": 10 } ]
        }
        """;

    private Mock<IOrderProcessor> _processor = null!;
    private Mock<ServiceBusMessageActions> _actions = null!;
    private ProcessOrder _function = null!;

    [SetUp]
    public void SetUp()
    {
        _processor = new Mock<IOrderProcessor>(MockBehavior.Strict);
        _actions = new Mock<ServiceBusMessageActions>();
        _function = new ProcessOrder(
            _processor.Object,
            Options.Create(new ProcessOrderOptions { MaxDeliveryCount = 5 }),
            NullLogger<ProcessOrder>.Instance);
    }

    [TestCase("not json")]
    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("""{ "orderId": "3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90", "lines": [ { "sku": "BRK-0042", "quantity": "two" } ] }""")]
    public async Task Malformed_body_is_dead_lettered_without_processing(string body)
    {
        var message = Message(body);

        await _function.RunAsync(message, _actions.Object, CancellationToken.None);

        VerifyDeadLettered(message, RejectionReasons.MalformedMessage);
        _processor.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Accepted_order_completes_the_message_and_passes_the_correlation_id()
    {
        _processor.Setup(p => p.ProcessAsync(It.IsAny<OrderMessage>(), "corr-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessingOutcome.Accepted(TestData.StoredOrder()));
        var message = Message(ValidBody, correlationId: "corr-1");

        await _function.RunAsync(message, _actions.Object, CancellationToken.None);

        _actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
        _actions.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Duplicate_order_completes_the_message_and_falls_back_to_message_id_for_correlation()
    {
        _processor.Setup(p => p.ProcessAsync(It.IsAny<OrderMessage>(), "msg-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessingOutcome.AlreadyProcessed(TestData.OrderId, Republished: false));
        var message = Message(ValidBody);

        await _function.RunAsync(message, _actions.Object, CancellationToken.None);

        _actions.Verify(a => a.CompleteMessageAsync(message, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task Rejected_order_is_dead_lettered_with_reason_and_bounded_description()
    {
        var longDescription = new string('x', 5000);
        _processor.Setup(p => p.ProcessAsync(It.IsAny<OrderMessage>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessingOutcome.Rejected(RejectionReasons.UnknownSku, longDescription));
        var message = Message(ValidBody);

        await _function.RunAsync(message, _actions.Object, CancellationToken.None);

        _actions.Verify(
            a => a.DeadLetterMessageAsync(
                message,
                It.IsAny<Dictionary<string, object>?>(),
                RejectionReasons.UnknownSku,
                It.Is<string?>(d => d!.Length == ProcessOrder.MaxDeadLetterDescriptionLength),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _actions.VerifyNoOtherCalls();
    }

    [TestCase(1)]
    [TestCase(5)]
    public void Transient_failure_is_rethrown_without_settling_so_service_bus_redelivers(int deliveryCount)
    {
        _processor.Setup(p => p.ProcessAsync(It.IsAny<OrderMessage>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TransientDependencyException("503"));

        Assert.That(
            () => _function.RunAsync(Message(ValidBody, deliveryCount: deliveryCount), _actions.Object, CancellationToken.None),
            Throws.TypeOf<TransientDependencyException>());
        _actions.VerifyNoOtherCalls();
    }

    private static ServiceBusReceivedMessage Message(string body, string? correlationId = null, int deliveryCount = 1) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: new BinaryData(Encoding.UTF8.GetBytes(body)),
            messageId: "msg-1",
            correlationId: correlationId,
            deliveryCount: deliveryCount);

    private void VerifyDeadLettered(ServiceBusReceivedMessage message, string reason) =>
        _actions.Verify(
            a => a.DeadLetterMessageAsync(
                message,
                It.IsAny<Dictionary<string, object>?>(),
                reason,
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
}
