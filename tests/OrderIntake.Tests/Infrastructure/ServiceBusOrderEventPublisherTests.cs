using System.Text.Json;
using Azure.Messaging.ServiceBus;
using OrderIntake.Core.Contracts;
using OrderIntake.Infrastructure.Messaging;
using OrderIntake.Tests.TestDoubles;

namespace OrderIntake.Tests.Infrastructure;

public class ServiceBusOrderEventPublisherTests
{
    [Test]
    public async Task Publishes_the_accepted_event_with_the_order_id_as_message_id()
    {
        ServiceBusMessage? sent = null;
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .Callback((ServiceBusMessage m, CancellationToken _) => sent = m)
            .Returns(Task.CompletedTask);

        await new ServiceBusOrderEventPublisher(sender.Object)
            .PublishAcceptedAsync(TestData.StoredOrder(), "corr-1", CancellationToken.None);

        Assert.That(sent, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(sent!.MessageId, Is.EqualTo("3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90"));
            Assert.That(sent.CorrelationId, Is.EqualTo("corr-1"));
            Assert.That(sent.ContentType, Is.EqualTo("application/json"));
            Assert.That(sent.Subject, Is.EqualTo(ServiceBusOrderEventPublisher.EventSubject));
        });

        var body = JsonSerializer.Deserialize<OrderAcceptedEvent>(sent!.Body.ToString(), OrderMessageSerializer.Options);
        Assert.That(body?.Total, Is.EqualTo(124.48m));
        Assert.That(body?.Lines, Has.Count.EqualTo(2));
        Assert.That(sent.Body.ToString(), Does.Contain("\"orderId\":"), "the event is camelCase JSON");
    }
}
