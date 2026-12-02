// Local developer tool: sends sample orders to the Service Bus emulator and inspects the results.
// Not part of the function app; see README "Run locally".
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;
using OrderIntake.Core;

const string EmulatorConnectionString =
    "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";
const string SupportSubscription = "support";

var connectionString = Environment.GetEnvironmentVariable("SERVICEBUS_CONNECTION_STRING") ?? EmulatorConnectionString;

if (args.Length == 0)
{
    return Usage();
}

await using var client = new ServiceBusClient(connectionString);

switch (args[0])
{
    case "send" when args.Length >= 2:
        await SendAsync(client, args[1], newId: args.Contains("--new-id"));
        return 0;
    case "peek-dlq":
        await PeekAsync(client.CreateReceiver(
            EntityNames.OrdersInboundQueue,
            new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter }));
        return 0;
    case "peek-accepted":
        await PeekAsync(client.CreateReceiver(EntityNames.OrdersAcceptedTopic, SupportSubscription));
        return 0;
    default:
        return Usage();
}

static async Task SendAsync(ServiceBusClient client, string path, bool newId)
{
    var json = await File.ReadAllTextAsync(path);
    JsonNode? node;
    try
    {
        node = JsonNode.Parse(json);
    }
    catch (System.Text.Json.JsonException)
    {
        node = null; // Deliberately malformed sample: send as-is.
    }

    if (newId && node is JsonObject order)
    {
        order["orderId"] = Guid.NewGuid().ToString();
        json = order.ToJsonString();
    }

    // The web shop is assumed to use the orderId as MessageId, like we do on the outbound topic.
    var orderId = (node as JsonObject)?["orderId"]?.GetValue<string>();
    var message = new ServiceBusMessage(json)
    {
        MessageId = Guid.TryParse(orderId, out _) ? orderId : Guid.NewGuid().ToString(),
        ContentType = "application/json",
    };

    await using var sender = client.CreateSender(EntityNames.OrdersInboundQueue);
    await sender.SendMessageAsync(message);
    Console.WriteLine($"Sent {Path.GetFileName(path)} to {EntityNames.OrdersInboundQueue} (MessageId {message.MessageId}, orderId {orderId}).");
}

static async Task PeekAsync(ServiceBusReceiver receiver)
{
    await using (receiver)
    {
        var messages = await receiver.PeekMessagesAsync(maxMessages: 50);
        Console.WriteLine($"{messages.Count} message(s) in {receiver.EntityPath}");
        foreach (var m in messages)
        {
            Console.WriteLine(new string('-', 60));
            Console.WriteLine($"MessageId:     {m.MessageId}");
            Console.WriteLine($"CorrelationId: {m.CorrelationId}");
            Console.WriteLine($"Subject:       {m.Subject}");
            Console.WriteLine($"DeliveryCount: {m.DeliveryCount}");
            if (m.DeadLetterReason is not null)
            {
                Console.WriteLine($"DLQ reason:    {m.DeadLetterReason}");
                Console.WriteLine($"DLQ detail:    {m.DeadLetterErrorDescription}");
            }

            Console.WriteLine(m.Body.ToString());
        }
    }
}

static int Usage()
{
    Console.WriteLine("""
        Usage:
          send <file.json> [--new-id]   Send an order to orders-inbound (--new-id replaces orderId with a fresh GUID)
          peek-dlq                      Peek the orders-inbound dead-letter queue
          peek-accepted                 Peek events on orders-accepted (subscription 'support')

        Uses SERVICEBUS_CONNECTION_STRING, or the local emulator if not set.
        """);
    return 1;
}
