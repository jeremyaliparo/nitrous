using System;
using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class TraySceneSyncTests
{
    // --- app-rule ownership (H05) -----------------------------------------------------------

    [Fact]
    public void NoOwnership_WhenNothingApplied()
    {
        Assert.False(TrayApplication.HasAnyAppRuleOwnership(false, false, false, false, false, -1, false));
    }

    [Theory]
    [InlineData(true, false, false, false, false, -1, false)]
    [InlineData(false, true, false, false, false, -1, false)]
    [InlineData(false, false, true, false, false, -1, false)]
    [InlineData(false, false, false, true, false, -1, false)]   // CPU overlay only
    [InlineData(false, false, false, false, true, -1, false)]   // GPU overlay only
    [InlineData(false, false, false, false, false, 2, false)]   // boost only
    [InlineData(false, false, false, false, false, -1, true)]   // CoolBoost only
    public void AnySingleOwnershipSource_Counts(
        bool rule, bool fan, bool audio, bool cpu, bool gpu, int boost, bool coolBoost)
    {
        Assert.True(TrayApplication.HasAnyAppRuleOwnership(rule, fan, audio, cpu, gpu, boost, coolBoost));
    }

    // --- scene profile sync (H04a) ----------------------------------------------------------

    [Fact]
    public void ProfileSync_OnlyAfterSuccessfulApply_AndDiffersFromClamped()
    {
        Assert.True(TrayApplication.ShouldSyncSceneProfile(
            setProfile: true, profileApplySucceeded: true, currentIsDefined: true,
            current: PowerProfile.Quiet, expectedClamped: PowerProfile.Balanced));
        // Refused/failed apply: the stale live mode must not be recorded.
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

    // --- fan sync (H04b) --------------------------------------------------------------------

    [Fact]
    public void FanSync_SkippedWhenModeLocksFans()
    {
        Assert.True(TrayApplication.ShouldSyncSceneFan(setFan: true, fansLocked: false));
        Assert.False(TrayApplication.ShouldSyncSceneFan(setFan: true, fansLocked: true));
        Assert.False(TrayApplication.ShouldSyncSceneFan(setFan: false, fansLocked: false));
    }

    [Fact]
    public void EffectiveFan_LockedModeForcesAuto()
    {
        Assert.Equal(FanProfile.Auto, TrayApplication.EffectiveFanFor(FanProfile.Max, fansLocked: true));
        Assert.Equal(FanProfile.Max, TrayApplication.EffectiveFanFor(FanProfile.Max, fansLocked: false));
        Assert.Equal(FanProfile.Auto, TrayApplication.EffectiveFanFor(FanProfile.Auto, fansLocked: false));
    }

    // --- CPU limits sync (H04c) -------------------------------------------------------------

    [Fact]
    public void CpuLimitSync_NeedsManagedPowerAndSceneLimits()
    {
        Assert.True(TrayApplication.ShouldSyncCpuLimits(manageCpuPower: true, sceneSetsCpuLimits: true));
        Assert.False(TrayApplication.ShouldSyncCpuLimits(manageCpuPower: false, sceneSetsCpuLimits: true));
        // Boost-only scene: limits sync stays off even when CPU power is managed.
        Assert.False(TrayApplication.ShouldSyncCpuLimits(manageCpuPower: true, sceneSetsCpuLimits: false));
        Assert.False(TrayApplication.ShouldSyncCpuLimits(manageCpuPower: false, sceneSetsCpuLimits: false));
    }

    [Theory]
    [InlineData(true, 2, true)]
    [InlineData(true, 1, true)]
    [InlineData(true, -1, false)]
    [InlineData(false, 2, false)]
    [InlineData(false, -1, false)]
    public void SceneSetsCpuBoost_RequiresSetCpuAndBoost(bool setCpu, int cpuBoost, bool expected)
    {
        var scene = new Scene { SetCpu = setCpu, CpuBoost = cpuBoost };
        Assert.Equal(expected, TrayApplication.SceneSetsCpuBoost(scene));
    }

    // --- GPU sync (H04d) --------------------------------------------------------------------

    [Fact]
    public void GpuSync_OverlayActiveOrCommittedProfileMatches_AndAwake()
    {
        // Overlay active: tuning profile is the scene's.
        Assert.True(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: true, gpuActive: true, gpuAsleep: false, tuningProfileMatchesActiveMode: false));
        // Post-commit (overlay cleared by dashboard): still syncs while profiles match.
        Assert.True(TrayApplication.ShouldSyncGpuTuning(
            setGpu: true, clockManagementEnabled: true, gpuActive: false, gpuAsleep: false, tuningProfileMatchesActiveMode: true));
        // Neither: the live keys belong to some other profile.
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
        // Stored negative clamped to 0, live 0: no diff, so the stored negative is preserved.
        Assert.False(TrayApplication.GpuTuningDiffersFromScene(
            liveCore: 0, liveMemory: 0, liveThermal: 80, liveClock: 2400,
            clampedSceneCore: 0, clampedSceneMemory: 0, sceneThermal: 80, sceneClock: 2400));
        // A real dashboard edit differs from the clamped scene values.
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
        // Thermal differs (80 -> 75) while offsets are stored-negative and live-clamped to 0:
        // the recorded offsets must keep the stored negatives, not the clamped live values.
        Assert.True(TrayApplication.GpuTuningDiffersFromScene(
            liveCore: 0, liveMemory: 0, liveThermal: 75, liveClock: 2400,
            clampedSceneCore: 0, clampedSceneMemory: 0, sceneThermal: 80, sceneClock: 2400));

        var recorded = TrayApplication.GpuOffsetsToRecord(
            sceneCore: -100, sceneMemory: -500, liveCore: 0, liveMemory: 0, negativeAdvancedAllowed: false);
        Assert.Equal(-100, recorded.Core);
        Assert.Equal(-500, recorded.Memory);

        // Per-field: only the negative side is preserved; a genuine live edit still records.
        var mixed = TrayApplication.GpuOffsetsToRecord(
            sceneCore: -100, sceneMemory: 200, liveCore: 0, liveMemory: 300, negativeAdvancedAllowed: false);
        Assert.Equal(-100, mixed.Core);
        Assert.Equal(300, mixed.Memory);

        // When negative offsets are allowed, live values record as-is.
        var allowed = TrayApplication.GpuOffsetsToRecord(
            sceneCore: -100, sceneMemory: -500, liveCore: -50, liveMemory: -250, negativeAdvancedAllowed: true);
        Assert.Equal(-50, allowed.Core);
        Assert.Equal(-250, allowed.Memory);
    }

    // --- overlay commit (H03) ---------------------------------------------------------------

    private sealed class FakeStore : SceneTuningOverlay.IOverlayStore
    {
        private readonly Dictionary<string, object?> _values = new();

        public T Get<T>(string key, T fallback) =>
            _values.TryGetValue(key, out var value) && value is not null
                ? (T)Convert.ChangeType(value, typeof(T))!
                : fallback;

        public void Save(string key, object value) => _values[key] = value;

        public void Delete(string key) => _values.Remove(key);

        public bool Has(string key) => _values.ContainsKey(key);
    }

    [Fact]
    public void CommitCpu_KeepsLiveValuesAndDropsSnapshot()
    {
        var store = new FakeStore();
        store.Save("CpuPowerCap_Performance", "45,55");
        var previous = SceneTuningOverlay.Store;
        SceneTuningOverlay.Store = store;
        try
        {
            SceneTuningOverlay.BeginCpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            store.Save("CpuPowerCap_Performance", "30,35");

            SceneTuningOverlay.CommitCpu();

            Assert.False(SceneTuningOverlay.CpuActive);
            Assert.Equal("30,35", store.Get("CpuPowerCap_Performance", ""));
            Assert.False(store.Has("SceneTuningCpuBase_Performance"));
        }
        finally
        {
            SceneTuningOverlay.Store = previous;
        }
    }

    [Fact]
    public void CommitGpu_KeepsLiveValuesAndDropsSnapshot()
    {
        var store = new FakeStore();
        store.Save("GpuCore_Performance", 150);
        var previous = SceneTuningOverlay.Store;
        SceneTuningOverlay.Store = store;
        try
        {
            SceneTuningOverlay.BeginGpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            store.Save("GpuCore_Performance", 25);

            SceneTuningOverlay.CommitGpu();

            Assert.False(SceneTuningOverlay.GpuActive);
            Assert.Equal(25, store.Get("GpuCore_Performance", 0));
            Assert.False(store.Has("SceneTuningGpuCore_Performance"));
        }
        finally
        {
            SceneTuningOverlay.Store = previous;
        }
    }
}
