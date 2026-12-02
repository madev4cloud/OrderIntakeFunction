namespace OrderIntake.Core;

/// <summary>
/// A dependency failed in a way that is expected to succeed later (throttling, 5xx, timeout, network).
/// It is deliberately not caught by the processor: it propagates so Service Bus redelivers the message.
/// </summary>
public sealed class TransientDependencyException : Exception
{
    public TransientDependencyException()
    {
    }

    public TransientDependencyException(string message)
        : base(message)
    {
    }

    public TransientDependencyException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
