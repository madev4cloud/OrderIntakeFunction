using System.ComponentModel.DataAnnotations;

namespace OrderIntake.Infrastructure.Pricing;

public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>Use the in-process <see cref="StubPricingClient"/> instead of calling the Pricing API.</summary>
    public bool UseStub { get; set; }

    /// <summary>Base address of the Pricing API, e.g. <c>https://pricing.internal.example/</c>. Required unless <see cref="UseStub"/>.</summary>
    public Uri? BaseUrl { get; set; }

    [Range(0, 10)]
    public int MaxRetryAttempts { get; set; } = 3;

    [Range(typeof(TimeSpan), "00:00:00.010", "00:00:30")]
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00.100", "00:01:00")]
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Upper bound across all in-process retries. Keep it well below the queue lock duration so a slow
    /// Pricing API hands the message back to Service Bus instead of holding it.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
