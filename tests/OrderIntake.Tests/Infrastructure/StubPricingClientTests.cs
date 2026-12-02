using OrderIntake.Core;
using OrderIntake.Infrastructure.Pricing;

namespace OrderIntake.Tests.Infrastructure;

public class StubPricingClientTests
{
    private readonly StubPricingClient _client = new();

    [Test]
    public async Task Catalogue_sku_is_found()
    {
        var result = await _client.GetPriceAsync("BRK-0042", CancellationToken.None);

        Assert.That(result.UnitPrice, Is.EqualTo(24.99m));
    }

    [Test]
    public async Task Other_sku_is_unknown()
    {
        var result = await _client.GetPriceAsync("XXX-9999", CancellationToken.None);

        Assert.That(result.IsFound, Is.False);
    }

    [Test]
    public void Err_prefixed_sku_simulates_a_transient_failure() =>
        Assert.That(() => _client.GetPriceAsync("ERR-0503", CancellationToken.None), Throws.TypeOf<TransientDependencyException>());
}
