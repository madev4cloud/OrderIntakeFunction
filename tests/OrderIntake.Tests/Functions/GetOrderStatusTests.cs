using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using OrderIntake.Core.Domain;
using OrderIntake.Core.Persistence;
using OrderIntake.Functions.Contracts;
using OrderIntake.Functions.Functions;
using OrderIntake.Tests.TestDoubles;

namespace OrderIntake.Tests.Functions;

public class GetOrderStatusTests
{
    private Mock<IOrderRepository> _repository = null!;
    private GetOrderStatus _function = null!;

    [SetUp]
    public void SetUp()
    {
        _repository = new Mock<IOrderRepository>(MockBehavior.Strict);
        _function = new GetOrderStatus(_repository.Object, NullLogger<GetOrderStatus>.Instance);
    }

    [TestCase("not-a-guid")]
    [TestCase("123")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task Invalid_id_returns_400_problem_without_hitting_the_store(string orderId)
    {
        var result = await _function.RunAsync(Request(), orderId, CancellationToken.None);

        AssertProblem(result, StatusCodes.Status400BadRequest);
        _repository.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Unknown_order_returns_404_problem()
    {
        _repository.Setup(r => r.GetAsync(TestData.OrderId, It.IsAny<CancellationToken>())).ReturnsAsync((StoredOrder?)null);

        var result = await _function.RunAsync(Request(), TestData.OrderId.ToString(), CancellationToken.None);

        AssertProblem(result, StatusCodes.Status404NotFound);
    }

    [Test]
    public async Task Known_order_returns_status_and_totals()
    {
        _repository.Setup(r => r.GetAsync(TestData.OrderId, It.IsAny<CancellationToken>())).ReturnsAsync(TestData.StoredOrder());

        var result = await _function.RunAsync(Request(), TestData.OrderId.ToString().ToUpperInvariant(), CancellationToken.None);

        var response = (result as OkObjectResult)?.Value as OrderStatusResponse;
        Assert.That(response, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(response!.OrderId, Is.EqualTo(TestData.OrderId));
            Assert.That(response.Status, Is.EqualTo("Accepted"));
            Assert.That(response.Subtotal, Is.EqualTo(124.48m));
            Assert.That(response.Discount, Is.Zero);
            Assert.That(response.Total, Is.EqualTo(124.48m));
            Assert.That(response.Lines, Has.Count.EqualTo(2));
        });
    }

    private static HttpRequest Request() => new DefaultHttpContext().Request;

    private static void AssertProblem(IActionResult result, int statusCode)
    {
        var objectResult = result as ObjectResult;
        Assert.That(objectResult?.StatusCode, Is.EqualTo(statusCode));
        Assert.That(objectResult!.Value, Is.InstanceOf<ProblemDetails>());
        Assert.That(objectResult.ContentTypes, Does.Contain("application/problem+json"));
    }
}
