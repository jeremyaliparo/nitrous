using Nitrous.Managers;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class Wave2ScenesTests
{
    [Theory]
    [InlineData("gone", new[] { "a", "b" }, true)]
    [InlineData("a", new[] { "a", "b" }, false)]
    [InlineData("", new[] { "a" }, false)]
    [InlineData(null, new[] { "a" }, false)]
    public void IsDanglingAutoSwitchId_DetectsDeletedScene(string? stored, string[] ids, bool expected) =>
        Assert.Equal(expected, SceneStore.IsDanglingAutoSwitchId(stored, ids));

    [Theory]
    // changedPl1, pl1, pl2 -> expected (pl1, pl2)
    [InlineData(true, 30, 40, 30, 40)]
    [InlineData(true, 50, 40, 50, 50)]
    [InlineData(false, 30, 20, 20, 20)]
    [InlineData(false, 10, 40, 10, 40)]
    public void CouplePl1Pl2_EnforcesPl1AtMostPl2(bool changedPl1, int pl1, int pl2, int want1, int want2)
    {
        var (got1, got2) = ScenesPage.CouplePl1Pl2(changedPl1, pl1, pl2);
        Assert.Equal((want1, want2), (got1, got2));
    }

    [Theory]
    [InlineData(0, 10, 125, 125)]       // uncapped sits at Maximum (no cap)
    [InlineData(30, 10, 125, 30)]
    [InlineData(200, 10, 125, 125)]     // saved cap above ceiling clamps down, never truncates sideways
    [InlineData(5, 10, 125, 10)]        // below floor clamps up
    public void ClampLimitValue_UncappedAndClamp(int saved, double min, double max, double expected) =>
        Assert.Equal(expected, ScenesPage.ClampLimitValue(saved, min, max));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void ShouldPreserveCaps_OnlyWhenCpuOnAndUntouched(bool setCpu, bool touched, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldPreserveCaps(setCpu, touched));
}
