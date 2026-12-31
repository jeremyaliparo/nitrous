using System;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneEditorRulesTests
{
    [Theory]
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
    [InlineData(0, 10, 125, 125)]
    [InlineData(30, 10, 125, 30)]
    [InlineData(200, 10, 125, 125)]
    [InlineData(5, 10, 125, 10)]
    public void ClampLimitValue_UncappedAndClamp(int saved, double min, double max, double expected) =>
        Assert.Equal(expected, ScenesPage.ClampLimitValue(saved, min, max));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(null, true, false)]
    public void CoolBoostDiffers_OnlyWhenKnownAndDifferent(bool? current, bool desired, bool expected) =>
        Assert.Equal(expected, ScenesPage.CoolBoostDiffers(current, desired));

    [Theory]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(null, 1, false)]
    [InlineData(2, -1, false)]
    public void BoostDiffers_OnlyWhenTargetSetAndDifferent(int? current, int target, bool expected) =>
        Assert.Equal(expected, ScenesPage.BoostDiffers(current, target));

    [Theory]
    [InlineData(45, 90, "45 W PL1 · 90 W PL2")]
    [InlineData(45, 0, "45 W PL1")]
    [InlineData(0, 0, "")]
    public void FormatIntelLimits_IncludesPl2(int pl1, int pl2, string expected) =>
        Assert.Equal(expected, ScenesPage.FormatIntelLimits(pl1, pl2));

    [Theory]
    [InlineData(60, 80, 40, "60 W PPT · 80 A EDC · 40 A TDC")]
    [InlineData(0, 80, 0, "80 A EDC")]
    [InlineData(0, 0, 0, "")]
    public void FormatAmdLimits_IncludesEdc(int ppt, int edc, int tdc, string expected) =>
        Assert.Equal(expected, ScenesPage.FormatAmdLimits(ppt, edc, tdc));

    [Theory]
    [InlineData(true, false, false, 0, false, true)]   // active, clean, saved, no drift -> Applied
    [InlineData(false, false, false, 0, false, false)] // inactive
    [InlineData(true, true, false, 0, false, false)]   // dirty
    [InlineData(true, false, true, 0, false, false)]   // unsaved
    [InlineData(true, false, false, 1, false, false)]  // drift
    [InlineData(true, false, false, 1, true, true)]    // pending apply masks stale live diffs
    public void ShouldShowApplied_OnlyActiveCleanSavedNoDiffs(
        bool isActive, bool dirty, bool unsaved, int diffCount, bool pendingApply, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldShowApplied(isActive, dirty, unsaved, diffCount, pendingApply));

    [Theory]
    [InlineData(true, 10, false, false)]  // in flight never refreshes
    [InlineData(true, 1, true, false)]    // in flight blocks even while pending
    [InlineData(false, 9, false, false)]  // idle throttle is 10 s
    [InlineData(false, 10, false, true)]
    [InlineData(false, 0.5, true, false)] // pending throttle is 1 s
    [InlineData(false, 1, true, true)]
    public void ShouldRefreshLiveValues_ThrottlesUnlessPending(
        bool inFlight, double sinceSeconds, bool pendingApply, bool expected) =>
        Assert.Equal(expected, ScenesPage.ShouldRefreshLiveValues(inFlight, TimeSpan.FromSeconds(sinceSeconds), pendingApply));

    [Theory]
    [InlineData("new-id", true)]
    [InlineData("saved-1", false)]
    [InlineData(null, false)]
    public void IsUnsavedScene_MatchesSavedIdsAndNull(string? editingId, bool expected) =>
        Assert.Equal(expected, ScenesPage.IsUnsavedScene(editingId, new[] { "saved-1", "saved-2" }));
}
