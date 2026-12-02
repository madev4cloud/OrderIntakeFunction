using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Processing;

/// <summary>Result of processing one inbound order. Transient failures are exceptions, not outcomes.</summary>
public abstract record ProcessingOutcome
{
    private ProcessingOutcome()
    {
    }

    /// <summary>The order was priced, stored and announced in this run.</summary>
    public sealed record Accepted(StoredOrder Order) : ProcessingOutcome;

    /// <summary>
    /// The order id was already stored (duplicate message, redelivery, or a concurrent instance won the race).
    /// <paramref name="Republished"/> is true when this run had to finish a previous run that stored but never published.
    /// </summary>
    public sealed record AlreadyProcessed(Guid OrderId, bool Republished) : ProcessingOutcome;

    /// <summary>A business failure that retrying cannot fix. The message must be dead-lettered.</summary>
    public sealed record Rejected(string Reason, string Description) : ProcessingOutcome;
}

/// <summary>Dead-letter reasons, used as the Service Bus <c>DeadLetterReason</c>.</summary>
public static class RejectionReasons
{
    public const string MalformedMessage = "MalformedMessage";
    public const string ValidationFailed = "ValidationFailed";
    public const string UnknownSku = "UnknownSku";
}
