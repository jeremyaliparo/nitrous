using System;
using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class SceneTuningOverlayTests
{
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

    private static void WithStore(FakeStore store, Action body)
    {
        var previous = SceneTuningOverlay.Store;
        SceneTuningOverlay.Store = store;
        try
        {
            body();
        }
        finally
        {
            SceneTuningOverlay.Store = previous;
        }
    }

    [Fact]
    public void CpuOverlayRestoresTheOriginalPair()
    {
        var store = new FakeStore();
        store.Save("CpuPowerCap_Performance", "45,55");

        WithStore(store, () =>
        {
            SceneTuningOverlay.BeginCpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            Assert.True(SceneTuningOverlay.CpuActive);
            Assert.Equal(PowerProfile.Performance, SceneTuningOverlay.CpuProfile);
            Assert.Equal(SceneTuningOverlay.OwnerScene, SceneTuningOverlay.CpuOwner);

            store.Save("CpuPowerCap_Performance", "30,35");

            SceneTuningOverlay.EndCpu();

            Assert.False(SceneTuningOverlay.CpuActive);
            Assert.Equal("45,55", store.Get("CpuPowerCap_Performance", ""));
            Assert.Equal("", SceneTuningOverlay.CpuOwner);
            Assert.False(store.Has("SceneTuningCpuBase_Performance"));
        });
    }

    [Fact]
    public void BeginCpuTwiceOnTheSameProfileKeepsTheOriginalSnapshot()
    {
        var store = new FakeStore();
        store.Save("CpuPowerCap_Performance", "45,55");

        WithStore(store, () =>
        {
            SceneTuningOverlay.BeginCpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            store.Save("CpuPowerCap_Performance", "30,35");

            SceneTuningOverlay.BeginCpu(PowerProfile.Performance, SceneTuningOverlay.OwnerApp, "s2");

            Assert.Equal(SceneTuningOverlay.OwnerApp, SceneTuningOverlay.CpuOwner);

            SceneTuningOverlay.EndCpu();

            Assert.Equal("45,55", store.Get("CpuPowerCap_Performance", ""));
        });
    }

    [Fact]
    public void BeginCpuOnAnotherProfileRestoresTheFirstOne()
    {
        var store = new FakeStore();
        store.Save("CpuPowerCap_Performance", "45,55");
        store.Save("CpuPowerCap_Balanced", "20,25");

        WithStore(store, () =>
        {
            SceneTuningOverlay.BeginCpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            store.Save("CpuPowerCap_Performance", "30,35");

            SceneTuningOverlay.BeginCpu(PowerProfile.Balanced, SceneTuningOverlay.OwnerScene, "s2");

            Assert.Equal("45,55", store.Get("CpuPowerCap_Performance", ""));
            Assert.Equal(PowerProfile.Balanced, SceneTuningOverlay.CpuProfile);

            store.Save("CpuPowerCap_Balanced", "15,15");
            SceneTuningOverlay.EndCpu();

            Assert.Equal("20,25", store.Get("CpuPowerCap_Balanced", ""));
        });
    }

    [Fact]
    public void GpuOverlayRestoresCoreMemoryThermalAndClock()
    {
        var store = new FakeStore();
        store.Save("GpuCore_Performance", 150);
        store.Save("GpuMemory_Performance", 400);
        store.Save("GpuThermal_Performance", 87);
        store.Save("GpuClockLimit_Performance", 2900);

        WithStore(store, () =>
        {
            SceneTuningOverlay.BeginGpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            Assert.True(SceneTuningOverlay.GpuActive);
            Assert.Equal(PowerProfile.Performance, SceneTuningOverlay.GpuProfile);

            store.Save("GpuCore_Performance", 0);
            store.Save("GpuMemory_Performance", 0);
            store.Save("GpuThermal_Performance", 75);
            store.Save("GpuClockLimit_Performance", 2400);

            SceneTuningOverlay.EndGpu();

            Assert.False(SceneTuningOverlay.GpuActive);
            Assert.Equal(150, store.Get("GpuCore_Performance", 0));
            Assert.Equal(400, store.Get("GpuMemory_Performance", 0));
            Assert.Equal(87, store.Get("GpuThermal_Performance", 0));
            Assert.Equal(2900, store.Get("GpuClockLimit_Performance", 0));
            Assert.False(store.Has("SceneTuningGpuCore_Performance"));
        });
    }

    [Fact]
    public void RestoreOnStartupRestoresAnActiveOverlay()
    {
        var store = new FakeStore();
        store.Save("CpuPowerCap_Performance", "45,55");
        store.Save("GpuCore_Performance", 150);

        WithStore(store, () =>
        {
            SceneTuningOverlay.BeginCpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");
            SceneTuningOverlay.BeginGpu(PowerProfile.Performance, SceneTuningOverlay.OwnerScene, "s1");

            store.Save("CpuPowerCap_Performance", "30,35");
            store.Save("GpuCore_Performance", 0);

            SceneTuningOverlay.RestoreOnStartup();

            Assert.False(SceneTuningOverlay.CpuActive);
            Assert.False(SceneTuningOverlay.GpuActive);
            Assert.Equal("45,55", store.Get("CpuPowerCap_Performance", ""));
            Assert.Equal(150, store.Get("GpuCore_Performance", 0));
        });
    }
}
