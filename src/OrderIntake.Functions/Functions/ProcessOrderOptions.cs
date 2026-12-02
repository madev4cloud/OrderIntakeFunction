using System.ComponentModel.DataAnnotations;

namespace OrderIntake.Functions.Functions;

public sealed class ProcessOrderOptions
{
    public const string SectionName = "ProcessOrder";

    /// <summary>
    /// Must match the <c>orders-inbound</c> queue's MaxDeliveryCount. Only used to log the last attempt
    /// before Service Bus dead-letters the message at Error level instead of Warning.
    /// </summary>
    [Range(1, 2000)]
    public int MaxDeliveryCount { get; set; } = 5;
}
