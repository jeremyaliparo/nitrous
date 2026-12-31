using System;
using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class TraySceneSyncTests
{
    [Fact]
    public void NoOwnership_WhenNothingApplied()
    {
        Assert.False(TrayApplication.HasAnyAppRuleOwnership(false, false, false, false, false, -1, false));
    }

    [Theory]
    [InlineData(true, false, false, false, false, -1, false)]
    [InlineData(false, true, false, false, false, -1, false)]
    [InlineData(false, false, true, false, false, -1, false)]
    [InlineData(false, false, false, true, false, -1, false)]
    [InlineData(false, false, false, false, true, -1, false)]
    [InlineData(false, false, false, false, false, 2, false)]
    [InlineData(false, false, false, false, false, -1, true)]
    public void AnySingleOwnershipSource_Counts(
        bool rule, bool fan, bool audio, bool cpu, bool gpu, int boost, bool coolBoost)
    {
        Assert.True(TrayApplication.HasAnyAppRuleOwnership(rule, fan, audio, cpu, gpu, boost, coolBoost));
    }

    [Fact]
    public void ProfileSync_OnlyAfterSuccessfulApply_AndDiffersFromClamped()
    {
        Assert.True(TrayApplication.ShouldSyncSceneProfile(
            setProfile: true, profileApplySucceeded: true, currentIsDefined: true,
            current: PowerProfile.Quiet, expectedClamped: PowerProfile.Balanced));
        Assert.False(TrayApplication.ShouldSyncSceneProfile(
            setProfile: true, profileApplySucceeded: false, currentIsDefined: true,
            current: PowerProfile.Quiet, expectedClamped: PowerProfile.Balanced));
        Assert.False(TrayApplication.ShouldSyncSceneProfile(
            setProfile: true, profileApplySucceeded: true, currentIsDefined: true,
            current: PowerProfile.Balanced, expectedClamped: PowerProfile.Balanced));
        Assert.False(TrayApplication.ShouldSyncSceneProfile(
            setProfile: false, profileApplySucceeded: true, currentIsDefined: true,
            current: PowerProfile.Quiet, expectedClamped: PowerProfile.Balanced));
        Assert.False(TrayApplication.ShouldSyncSceneProfile(
            setProfile: true, profileApplySucceeded: true, currentIsDefined: false,
            current: PowerProfile.Quiet, expectedClamped: PowerProfile.Balanced));
    }

    [Theory]
    [InlineData(true, 0, true)]   // 0 = Disabled is still an explicit boost setting
    [InlineData(true, 2, true)]
    [InlineData(true, -1, false)]
    [InlineData(false, 2, false)]
    [InlineData(false, -1, false)]
    public void SceneSetsCpuBoost_RequiresSetCpuAndBoost(bool setCpu, int cpuBoost, bool expected)
    {
        var scene = new Scene { SetCpu = setCpu, CpuBoost = cpuBoost };
        Assert.Equal(expected, TrayApplication.SceneSetsCpuBoost(scene));
    }

    [Fact]
    public void GpuSync_OverlayActiveOrCommittedProfileMatches_AndAwake()
    {
        Assert.True(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: true, gpuActive: true, gpuAsleep: false, tuningProfileMatchesActiveMode: false));
        Assert.True(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: true, gpuActive: false, gpuAsleep: false, tuningProfileMatchesActiveMode: true));
        Assert.False(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: true, gpuActive: false, gpuAsleep: false, tuningProfileMatchesActiveMode: false));
        Assert.False(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: true, gpuActive: true, gpuAsleep: true, tuningProfileMatchesActiveMode: true));
        Assert.False(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: false, gpuActive: true, gpuAsleep: false, tuningProfileMatchesActiveMode: true));
        Assert.False(TrayApplication.ShouldSyncGpuTuning(
            setGpu: false, clockManagementEnabled: true, gpuActive: true, gpuAsleep: false, tuningProfileMatchesActiveMode: true));
    }

    [Fact]
    public void GpuDiff_ComparesAgainstClampedSceneOffsets()
    {
        Assert.False(TrayApplication.GpuTuningDiffersFromScene(
            liveCore: 0, liveMemory: 0, liveThermal: 80, liveClock: 2400,
            clampedSceneCore: 0, clampedSceneMemory: 0, sceneThermal: 80, sceneClock: 2400));
        Assert.True(TrayApplication.GpuTuningDiffersFromScene(
            liveCore: 50, liveMemory: 0, liveThermal: 80, liveClock: 2400,
            clampedSceneCore: 0, clampedSceneMemory: 0, sceneThermal: 80, sceneClock: 2400));
        Assert.True(TrayApplication.GpuTuningDiffersFromScene(
            liveCore: 0, liveMemory: 0, liveThermal: 75, liveClock: 2400,
            clampedSceneCore: 0, clampedSceneMemory: 0, sceneThermal: 80, sceneClock: 2400));
        Assert.True(TrayApplication.GpuTuningDiffersFromScene(
            liveCore: 0, liveMemory: 0, liveThermal: 80, liveClock: 2000,
            clampedSceneCore: 0, clampedSceneMemory: 0, sceneThermal: 80, sceneClock: 2400));
    }

    [Fact]
    public void GpuOffsetsToRecord_PreservesStoredNegativesWhenDisallowed_EvenWhenThermalDiffers()
    {
        var recorded = TrayApplication.GpuOffsetsToRecord(
            sceneCore: -100, sceneMemory: -500, liveCore: 0, liveMemory: 0, negativeAdvancedAllowed: false);
        Assert.Equal(-100, recorded.Core);
        Assert.Equal(-500, recorded.Memory);

        var mixed = TrayApplication.GpuOffsetsToRecord(
            sceneCore: -100, sceneMemory: 200, liveCore: 0, liveMemory: 300, negativeAdvancedAllowed: false);
        Assert.Equal(-100, mixed.Core);
        Assert.Equal(300, mixed.Memory);

        var allowed = TrayApplication.GpuOffsetsToRecord(
            sceneCore: -100, sceneMemory: -500, liveCore: -50, liveMemory: -250, negativeAdvancedAllowed: true);
        Assert.Equal(-50, allowed.Core);
        Assert.Equal(-250, allowed.Memory);
    }

    [Theory]
    [InlineData(true, false, false, "", true)]
    [InlineData(true, false, false, null, true)]
    [InlineData(false, false, false, "", false)]
    [InlineData(true, true, false, "", false)]
    [InlineData(true, false, true, "", false)]
    [InlineData(true, false, false, "scene-id", false)]
    public void ShouldEndDeletedScene_OnlyAfterStartupAndNoApply(
        bool startupApplyDone, bool baseApplying, bool sceneApplying, string? activeId, bool expected)
    {
        Assert.Equal(expected, TrayApplication.ShouldEndDeletedScene(startupApplyDone, baseApplying, sceneApplying, activeId));
    }
}
