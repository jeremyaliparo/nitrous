using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

[Trait("Category", "HostIntegration")]
public sealed class HostIntegrationTests
{
    [Fact]
    public void EnumerateShortcuts_SkipsInaccessibleSubfolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "Nitrous-NvidiaTools-" + Guid.NewGuid().ToString("N"));
        var blocked = Path.Combine(root, "Programas");
        Directory.CreateDirectory(blocked);
        var visible = Path.Combine(root, "NVIDIA App.lnk");
        var hidden = Path.Combine(blocked, "Hidden.lnk");
        File.WriteAllText(visible, string.Empty);
        File.WriteAllText(hidden, string.Empty);

        try
        {
            RunIcacls(blocked, "/deny", "*S-1-1-0:(OI)(CI)(RX)");

            var results = NvidiaTools.EnumerateShortcuts(root);

            Assert.Contains(visible, results);
            Assert.DoesNotContain(hidden, results);
        }
        finally
        {
            try { RunIcacls(blocked, "/remove:d", "*S-1-1-0"); } catch { }
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void RunIcacls(string folder, string verb, string sidAce)
    {
        var start = new ProcessStartInfo("icacls.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(folder);
        start.ArgumentList.Add(verb);
        start.ArgumentList.Add(sidAce);

        using var process = Process.Start(start);
        Assert.NotNull(process);
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(10000), "icacls timed out.");
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task OverlayTelemetrySampler_ConcurrentSamplesDoNotThrowOrCorrupt()
    {
        var sampler = new OverlayTelemetrySampler();
        using var gpu = new NvidiaGpuManager();
        var mask = MonitorMetric.CpuLoad | MonitorMetric.Ram | MonitorMetric.Battery | MonitorMetric.PowerMode;

        var tasks = new Task<OverlayTelemetrySnapshot>[6];
        for (var i = 0; i < tasks.Length; i++)
            tasks[i] = sampler.SampleAsync(mask, gpu, PowerProfile.Balanced, CancellationToken.None);

        var snapshots = await Task.WhenAll(tasks);
        foreach (var snapshot in snapshots)
        {
            Assert.Equal(PowerProfile.Balanced, snapshot.Profile);
            Assert.True(snapshot.RamTotalGb > 0);
            Assert.InRange(snapshot.RamPercent, 0, 100);
        }

        sampler.Reset();
    }

    [Fact]
    public void GpuPowerState_Query_DoesNotThrow()
    {
        var state = GpuPowerState.Query();
        Assert.True(Enum.IsDefined(state));
    }

    [Fact]
    public void SystemInfoManager_BatteryIoctlMatchesWmi()
    {
        var ioctl = SystemInfoManager.ReadBatteryPowerClassDriver();
        var wmi = SystemInfoManager.ReadBatteryPowerWmi();

        if (ioctl is not null)
        {
            Assert.Equal(wmi.PowerOnline, ioctl.PowerOnline);
            Assert.Equal(wmi.Charging, ioctl.Charging);
            Assert.Equal(wmi.Discharging, ioctl.Discharging);
            Assert.True(ioctl.VoltageMv >= 0);
            Assert.True(ioctl.ChargeRateMw >= 0);
            Assert.True(ioctl.DischargeRateMw >= 0);
        }
    }

    [Fact]
    public void ReadLatestPowerTroubleshooterXml_DoesNotThrow()
    {
        var xml = PowerResumeDetector.ReadLatestPowerTroubleshooterXml();
        Assert.True(xml is null || xml.Contains("Event", StringComparison.Ordinal));
    }
}
