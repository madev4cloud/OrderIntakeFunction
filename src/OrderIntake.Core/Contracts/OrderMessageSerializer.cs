using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace OrderIntake.Core.Contracts;

public static class OrderMessageSerializer
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Deserializes an inbound order body. Returns <c>false</c> (with a human readable error) for anything
    /// that is not a JSON object matching the contract, so the caller can dead-letter it instead of retrying.
    /// </summary>
    public static bool TryDeserialize(
        ReadOnlySpan<byte> body,
        [NotNullWhen(true)] out OrderMessage? message,
        [NotNullWhen(false)] out string? error)
    {
        try
        {
            message = JsonSerializer.Deserialize<OrderMessage>(body, Options);
        }
        catch (JsonException ex)
        {
            message = null;
            error = $"Body is not a valid order JSON document: {ex.Message}";
            return false;
        }

        if (message is null)
        {
            error = "Body is empty or the JSON literal 'null'.";
            return false;
        }

        error = null;
        return true;
    }
}
