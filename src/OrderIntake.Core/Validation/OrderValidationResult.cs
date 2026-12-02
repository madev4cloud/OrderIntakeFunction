using System.Diagnostics.CodeAnalysis;
using OrderIntake.Core.Domain;

namespace OrderIntake.Core.Validation;

public sealed record OrderValidationResult
{
    private OrderValidationResult(Order? order, IReadOnlyList<string> errors)
    {
        Order = order;
        Errors = errors;
    }

    public Order? Order { get; }

    public IReadOnlyList<string> Errors { get; }

    [MemberNotNullWhen(true, nameof(Order))]
    public bool IsValid => Order is not null;

    public static OrderValidationResult Valid(Order order) => new(order, []);

    public static OrderValidationResult Invalid(IReadOnlyList<string> errors) => new(null, [.. errors]);
}
