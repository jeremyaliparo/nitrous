using Nitrous.Managers;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneEditorRulesTests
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

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void GpuToggleState_FollowsManageGpuClocks(bool manage, bool enabled, bool showNote)
    {
        var (gotEnabled, gotShowNote) = ScenesPage.GpuToggleState(manage);
        Assert.Equal((enabled, showNote), (gotEnabled, gotShowNote));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ShouldShowGpuDiff_RequiresToggleAndManagement(bool toggleOn, bool manage, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldShowGpuDiff(toggleOn, manage));

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void CpuToggleState_FollowsManageCpuPower(bool manage, bool enabled, bool showNote)
    {
        var (gotEnabled, gotShowNote) = ScenesPage.CpuToggleState(manage);
        Assert.Equal((enabled, showNote), (gotEnabled, gotShowNote));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ShouldShowCpuDiff_RequiresToggleAndManagement(bool toggleOn, bool manage, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldShowCpuDiff(toggleOn, manage));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(null, true, false)]   // unknown live state never fabricates a diff
    public void CoolBoostDiffers_OnlyWhenKnownAndDifferent(bool? current, bool desired, bool expected) =>
        Assert.Equal(expected, ScenesPage.CoolBoostDiffers(current, desired));

    [Theory]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(null, 1, false)]
    [InlineData(2, -1, false)]        // "leave unchanged" never differs
    public void BoostDiffers_OnlyWhenTargetSetAndDifferent(int? current, int target, bool expected) =>
        Assert.Equal(expected, ScenesPage.BoostDiffers(current, target));

    [Theory]
    [InlineData(45, 90, "45 W PL1 · 90 W PL2")]
    [InlineData(45, 0, "45 W PL1")]
    [InlineData(0, 0, "")]
    public void FormatIntelLimits_IncludesPl2(int pl1, int pl2, string expected) =>
        Assert.Equal(expected, ScenesPage.FormatIntelLimits(pl1, pl2));

    [Theory]
    [InlineData(true, false, false, 0, false, true)]    // active, clean, saved, no drift -> Applied
    [InlineData(false, false, false, 0, false, false)]  // inactive
    [InlineData(true, true, false, 0, false, false)]    // dirty
    [InlineData(true, false, true, 0, false, false)]    // unsaved
    [InlineData(true, false, false, 1, false, false)]   // drift
    [InlineData(true, true, true, 2, false, false)]
    [InlineData(true, false, false, 1, true, true)]     // pending apply masks stale live diffs
    [InlineData(true, false, false, 0, true, true)]     // active/clean/diff0 with pending
    [InlineData(false, false, false, 1, true, false)]   // inactive with pending
    [InlineData(true, true, false, 1, true, false)]     // dirty with pending
    [InlineData(true, false, true, 1, true, false)]     // unsaved with pending
    public void ShouldShowApplied_OnlyActiveCleanSavedNoDiffs(bool isActive, bool dirty, bool unsaved, int diffCount, bool pendingApply, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldShowApplied(isActive, dirty, unsaved, diffCount, pendingApply));

    [Theory]
    [InlineData(true, 10, false, false)]   // in flight never refreshes
    [InlineData(true, 1, true, false)]     // in flight blocks even while pending
    [InlineData(false, 9, false, false)]   // idle throttle is 10 s
    [InlineData(false, 10, false, true)]
    [InlineData(false, 0.5, true, false)]  // pending throttle is 1 s
    [InlineData(false, 1, true, true)]
    [InlineData(false, 9, true, true)]
    public void ShouldRefreshLiveValues_ThrottlesUnlessPending(bool inFlight, double sinceSeconds, bool pendingApply, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldRefreshLiveValues(inFlight, TimeSpan.FromSeconds(sinceSeconds), pendingApply));

    [Theory]
    [InlineData(60, 80, 40, "60 W PPT · 80 A EDC · 40 A TDC")]
    [InlineData(0, 80, 0, "80 A EDC")]
    [InlineData(0, 0, 0, "")]
    public void FormatAmdLimits_IncludesEdc(int ppt, int edc, int tdc, string expected) =>
        Assert.Equal(expected, ScenesPage.FormatAmdLimits(ppt, edc, tdc));
}
