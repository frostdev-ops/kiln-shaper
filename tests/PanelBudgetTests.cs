using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelBudgetTests
{
    [Fact] public void Preview_budget_uses_the_existing_client_config_and_enforces_its_range()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
        var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "panel-budget-test");
        Assert.Equal(2000, config.Value.FallbackFaceBudget);
        Assert.Same(config, Config.Find(config.Id));
        Assert.False(config.TrySet("fallbackFaceBudget", 99, out _));
        Assert.True(config.TrySet("fallbackFaceBudget", 3100, out var error), error);
        Assert.Equal(3100, config.Value.FallbackFaceBudget);
        Assert.Contains("3100", File.ReadAllText(config.FilePath));
        });
    }
}
