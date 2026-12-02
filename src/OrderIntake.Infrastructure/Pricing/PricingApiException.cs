namespace OrderIntake.Infrastructure.Pricing;

/// <summary>
/// The Pricing API answered, but not in a way the contract allows (e.g. 401, or a body without a price).
/// Not a business failure and not known to be transient, so it is left to Service Bus redelivery and the DLQ.
/// </summary>
public sealed class PricingApiException : Exception
{
    public PricingApiException()
    {
    }

    public PricingApiException(string message)
        : base(message)
    {
    }

    public PricingApiException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
