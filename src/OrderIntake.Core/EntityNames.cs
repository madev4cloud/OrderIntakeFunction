namespace OrderIntake.Core;

/// <summary>
/// Service Bus entity names from the brief. They are constants because the trigger attribute needs a
/// compile-time value; the namespace/connection is the configurable part.
/// </summary>
public static class EntityNames
{
    public const string OrdersInboundQueue = "orders-inbound";

    public const string OrdersAcceptedTopic = "orders-accepted";
}
