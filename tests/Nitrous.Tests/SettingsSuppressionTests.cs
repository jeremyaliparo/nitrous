using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class SettingsSuppressionTests
{
    [Fact]
    public void SuppressWrites_BlocksRegistryWrites()
    {
        SettingsManager.SuppressWrites = true;
        const string key = "__nitrous_suppressed_test__";

        Assert.True(SettingsManager.TrySave(key, 1));
        Assert.False(SettingsManager.TryGet<int>(key, out _));
        Assert.Equal(-1, SettingsManager.Get<int>(key, -1));

        var ex = Record.Exception(() => SettingsManager.Delete(key));
        Assert.Null(ex);
        Assert.True(SettingsManager.SuppressWrites);
    }
}
