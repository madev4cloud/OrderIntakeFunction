using System.Text.RegularExpressions;
using OrderIntake.Core.Contracts;
using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Validation;

/// <summary>
/// Validates an untrusted <see cref="OrderMessage"/> (R2) and, when valid, maps it to a domain <see cref="Order"/>.
/// All problems are collected so a dead-lettered message tells support everything that is wrong at once.
/// </summary>
public static partial class OrderValidator
{
    public const int MinLines = 1;
    public const int MaxLines = 50;
    public const int MinQuantity = 1;
    public const int MaxQuantity = 1000;

    public static OrderValidationResult Validate(OrderMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var errors = new List<string>();

        if (!Guid.TryParse(message.OrderId, out var orderId) || orderId == Guid.Empty)
        {
            errors.Add($"orderId '{message.OrderId}' must be a non-empty GUID.");
        }

        if (string.IsNullOrWhiteSpace(message.CustomerId))
        {
            errors.Add("customerId must not be empty.");
        }

        if (message.Currency is null || !CurrencyPattern().IsMatch(message.Currency))
        {
            errors.Add($"currency '{message.Currency}' must be a 3-letter upper-case ISO 4217 code.");
        }

        var lines = ValidateLines(message.Lines, errors);

        if (errors.Count > 0)
        {
            return OrderValidationResult.Invalid(errors);
        }

        return OrderValidationResult.Valid(new Order(
            orderId,
            message.CustomerId!,
            message.Currency!,
            message.PlacedAtUtc,
            lines));
    }

    private static OrderLine[] ValidateLines(IReadOnlyList<OrderLineMessage?>? lines, List<string> errors)
    {
        if (lines is null || lines.Count is < MinLines or > MaxLines)
        {
            errors.Add($"lines must contain between {MinLines} and {MaxLines} items (was {lines?.Count ?? 0}).");
            return [];
        }

        var result = new OrderLine[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line is null)
            {
                errors.Add($"lines[{i}] must not be null.");
                continue;
            }

            if (line.Sku is null || !SkuPattern().IsMatch(line.Sku))
            {
                errors.Add($"lines[{i}].sku '{line.Sku}' must match the format AAA-0000.");
            }

            if (line.Quantity is not { } quantity || quantity is < MinQuantity or > MaxQuantity)
            {
                errors.Add($"lines[{i}].quantity '{line.Quantity}' must be between {MinQuantity} and {MaxQuantity}.");
            }

            result[i] = new OrderLine(line.Sku!, line.Quantity.GetValueOrDefault());
        }

        return result;
    }

    // [0-9] rather than \d so non-ASCII digits are rejected; \z rather than $ so a trailing newline is rejected.
    [GeneratedRegex(@"^[A-Z]{3}-[0-9]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SkuPattern();

    [GeneratedRegex(@"^[A-Z]{3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern();
}
