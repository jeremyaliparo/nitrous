using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nitrous.Diagnostics;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Nitrous.Ui;
using Nitrous.Ui.Desktop;
using Xunit;

namespace Nitrous.Tests;

public sealed class DashboardStateTests
{
    [Fact]
    public void ActionDebouncer_CoalescesFlushesAndReusesCleanly()
    {
        using var debouncer = new ActionDebouncer();
        using var firstFired = new ManualResetEventSlim(false);
        using var secondFired = new ManualResetEventSlim(false);
        var count = 0;
        var lastValue = 0;

        debouncer.Debounce(30, () => { Interlocked.Increment(ref count); lastValue = 1; });
        debouncer.Debounce(30, () => { Interlocked.Increment(ref count); lastValue = 2; });
        debouncer.Debounce(30, () => { Interlocked.Increment(ref count); lastValue = 3; firstFired.Set(); });

        Assert.True(firstFired.Wait(TimeSpan.FromSeconds(1)));
        Assert.Equal(1, count);
        Assert.Equal(3, lastValue);

        debouncer.Debounce(30, () => { Interlocked.Increment(ref count); lastValue = 4; secondFired.Set(); });
        Assert.True(secondFired.Wait(TimeSpan.FromSeconds(1)));
        Assert.Equal(2, count);
        Assert.Equal(4, lastValue);

        debouncer.Debounce(5000, () => { Interlocked.Increment(ref count); lastValue = 99; });
        debouncer.Flush();
        Assert.Equal(3, count);
        Assert.Equal(99, lastValue);
    }

    [Fact]
    public async Task ActionDebouncer_CancelDropsPendingAction()
    {
        using var debouncer = new ActionDebouncer();
        using var fired = new ManualResetEventSlim(false);
        var count = 0;

        debouncer.Debounce(20, () => Interlocked.Increment(ref count));
        debouncer.Cancel();
        await Task.Delay(60);
        Assert.Equal(0, count);

        debouncer.Flush();
        Assert.Equal(0, count);

        debouncer.Debounce(20, () => { Interlocked.Increment(ref count); fired.Set(); });
        Assert.True(fired.Wait(TimeSpan.FromSeconds(1)));
        Assert.Equal(1, count);
    }

    [Fact]
    public void ResolveNormalSize_PrefersLiveThenRestoreThenSaved()
    {
        Assert.Equal((1400, 900), DesktopDashboard.ResolveNormalSize(true, 1400, 900, 1200, 800, 1280, 820));
        Assert.Equal((1200, 800), DesktopDashboard.ResolveNormalSize(false, 1920, 1080, 1200, 800, 1280, 820));
        Assert.Equal((1280, 820), DesktopDashboard.ResolveNormalSize(false, 1920, 1080, double.NaN, 0, 1280, 820));
        Assert.Equal((1200, 800), DesktopDashboard.ResolveNormalSize(true, double.NaN, double.NaN, 1200, 800, 1280, 820));
    }

    [Theory]
    [InlineData(WindowState.Normal, true, true, long.MaxValue, true)]
    [InlineData(WindowState.Normal, true, false, 50, true)]
    [InlineData(WindowState.Normal, true, false, 500, true)]
    [InlineData(WindowState.Normal, true, false, 501, false)]
    [InlineData(WindowState.Normal, true, false, long.MaxValue, false)]
    [InlineData(WindowState.Normal, false, true, 0, false)]
    [InlineData(WindowState.Maximized, true, true, 0, false)]
    public void ShouldRestoreMaximized_CoversTaskbarRestoreAndSecondRestore(
        WindowState state, bool wasMaximized, bool fromMinimized, long msSinceRestore, bool expected) =>
        Assert.Equal(expected, DesktopDashboard.ShouldRestoreMaximized(state, wasMaximized, fromMinimized, msSinceRestore));

    [Theory]
    [InlineData(true, 4, 10.0, 115.0, true)]
    [InlineData(true, 1, 10.0, 115.0, false)]
    [InlineData(false, 4, 10.0, 115.0, false)]
    [InlineData(true, 4, 80.0, 115.0, false)]
    [InlineData(true, null, 10.0, 115.0, false)]
    [InlineData(true, 4, 10.0, 0.0, false)]
    [InlineData(true, 6, 10.0, 115.0, true)]
    public void DashboardViewModel_ChargerLimitsDevice(bool online, int? adapter, double enforced, double max, bool expected) =>
        Assert.Equal(expected, DashboardViewModel.ChargerLimitsDevice(online, adapter, enforced, max));

    [Fact]
    public void PropVariant_Is24BytesOn64Bit()
    {
        if (Environment.Is64BitProcess)
            Assert.Equal(24, System.Runtime.InteropServices.Marshal.SizeOf<PropVariant>());
    }

    [Theory]
    [InlineData("https://github.com/jeremyaliparo/nitrous/releases/tag/v0.22.1", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("http://github.com/jeremyaliparo/nitrous", false)]
    [InlineData("https://github.com:8443/jeremyaliparo/nitrous", false)]
    [InlineData("https://evil.example.com/Nitrous.exe", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UpdateManager_IsTrustedUrl_EnforcesHttpsGitHubHosts(string? url, bool expected) =>
        Assert.Equal(expected, UpdateManager.IsTrustedUrl(url));

    [Theory]
    [InlineData("v0.22.1", 0, 22, 1, false)]
    [InlineData("0.23.0-test.8", 0, 23, 0, true)]
    [InlineData("1.2.3", 1, 2, 3, false)]
    public void UpdateManager_TryParseTag_ParsesCoreAndPrerelease(
        string tag, int major, int minor, int build, bool prerelease)
    {
        Assert.True(UpdateManager.TryParseTag(tag, out var version, out var isPrerelease));
        Assert.Equal(new Version(major, minor, build), version);
        Assert.Equal(prerelease, isPrerelease);
    }

    [Fact]
    public void DiagnosticsRedactor_RedactsSensitiveTokens()
    {
        var input = @"C:\Users\Alice\AppData\Local\Nitrous ip=192.168.1.42 mac=AA:BB:CC:DD:EE:FF " +
                    "sid=S-1-5-21-100-200-300-1001 mail=user@example.com ipv6=2001:0db8:85a3::8a2e:0370:7334";

        var redacted = DiagnosticsRedactor.Redact(input);

        Assert.DoesNotContain("Alice", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168.1.42", redacted);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", redacted);
        Assert.DoesNotContain("S-1-5-21-100-200-300-1001", redacted);
        Assert.DoesNotContain("user@example.com", redacted);
        Assert.Contains("<ip>", redacted);
        Assert.Contains("<mac>", redacted);
        Assert.Contains("<sid>", redacted);
        Assert.Contains("<email>", redacted);
        Assert.Contains("<ipv6>", redacted);
    }

    [Fact]
    public void ProcessEventWatcher_BuildWqlQuery_EscapesBackslashesAndQuotes()
    {
        var wql = ProcessEventWatcher.BuildWqlQuery("Win32_ProcessStartTrace", [@"dir\my'app.exe"]);
        Assert.Equal(@"SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName = 'dir\\my\'app.exe'", wql);
    }

    [Fact]
    public void CrossProcessSignal_NotifiesReceiver()
    {
        var name = $@"Local\Nitrous.Test.{Guid.NewGuid():N}";
        using var receiver = CrossProcessSignal.CreateReceiver(name, "Test");
        Assert.False(receiver.WaitOne(0));

        CrossProcessSignal.Notify(name, "Test", "failed");
        Assert.True(receiver.WaitOne(1000));
    }
}
