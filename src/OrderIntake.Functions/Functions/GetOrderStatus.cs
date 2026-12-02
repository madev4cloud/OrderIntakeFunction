using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using OrderIntake.Core.Persistence;
using OrderIntake.Functions.Contracts;

namespace OrderIntake.Functions.Functions;

/// <summary>
/// R8: <c>GET /api/orders/{orderId}</c> for support staff.
/// 400 for an id that is not a GUID, 404 when no accepted order exists, 200 with status and totals otherwise.
/// </summary>
public sealed partial class GetOrderStatus(IOrderRepository repository, ILogger<GetOrderStatus> logger)
{
    [Function(nameof(GetOrderStatus))]
    public async Task<IActionResult> RunAsync(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "orders/{orderId}")] HttpRequest request,
        string orderId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // No {orderId:guid} route constraint on purpose: a constraint would turn a bad id into a confusing 404.
        if (!Guid.TryParse(orderId, out var id) || id == Guid.Empty)
        {
            LogInvalidOrderId();
            return Problem(StatusCodes.Status400BadRequest, "Invalid order id", "orderId must be a non-empty GUID.", request);
        }

        using var scope = logger.BeginScope(new Dictionary<string, object?> { ["OrderId"] = id });

        var order = await repository.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (order is null)
        {
            LogNotFound(id);
            return Problem(
                StatusCodes.Status404NotFound,
                "Order not found",
                $"No accepted order with id {id}. It may not have been processed yet, or it was rejected (see the orders-inbound dead-letter queue).",
                request);
        }

        return new OkObjectResult(OrderStatusResponse.From(order));
    }

    private static ObjectResult Problem(int statusCode, string title, string detail, HttpRequest request) =>
        new(new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = request.Path,
        })
        {
            StatusCode = statusCode,
            ContentTypes = { "application/problem+json" },
        };

    [LoggerMessage(EventId = 4000, Level = LogLevel.Information, Message = "Order status requested with an invalid order id")]
    private partial void LogInvalidOrderId();

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Order {OrderId} not found")]
    private partial void LogNotFound(Guid orderId);
}
