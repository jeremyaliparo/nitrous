using System;
using System.Threading;
using Nitrous.Enums;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class AcerWmiProtocolTests
{
    [Fact]
    public void WindowsKeyPayload_MatchesAcerHardwareService()
    {
        Assert.Equal(0x1000002UL, AcerWmiProtocol.WindowsKeyPayload(true));
        Assert.Equal(0x2UL, AcerWmiProtocol.WindowsKeyPayload(false));
    }

    [Theory]
    [InlineData(0x0001000001000000UL, true)]  // AN16S-61: enabled + overdrive on
    [InlineData(0x0001000000000000UL, true)]  // byte 3 = 0, disabled is still supported
    [InlineData((0xFFUL << 24) | (1UL << 48), false)]
    [InlineData(0x02UL << 24, false)]
    public void WindowsKeySupported_OnlyZeroOrOneInByte3(ulong output, bool expected)
    {
        Assert.Equal(expected, AcerWmiProtocol.WindowsKeySupported(output));
    }

    [Theory]
    [InlineData(0x0001000001000000UL, true)]
    [InlineData(0x0001000000000000UL, false)]
    [InlineData(0x0000000001000000UL, true)]  // byte 3 alone
    [InlineData(0x0100000000000000UL, false)] // overdrive byte alone does not count
    public void WindowsKeyEnabled_ReadsByte3IgnoringOverdrive(ulong output, bool expected)
    {
        Assert.Equal(expected, AcerWmiProtocol.WindowsKeyEnabled(output));
    }

    [Fact]
    public void LcdOverdriveHelpers_Unchanged()
    {
        Assert.Equal(0x10UL | (1UL << 48), AcerWmiProtocol.LcdOverdrivePayload(true));
        Assert.True(AcerWmiProtocol.LcdOverdriveOn(1UL << 48));
        Assert.False(AcerWmiProtocol.LcdOverdriveOn(0UL));
        Assert.True(AcerWmiProtocol.LcdOverdriveSupported(0UL));
        Assert.True(AcerWmiProtocol.LcdOverdriveSupported(1UL << 48));
        Assert.False(AcerWmiProtocol.LcdOverdriveSupported(0xFFUL << 48));
    }

    [Fact]
    public void AcerWmiProtocol_BitPackingMatchesContract()
    {
        Assert.Equal(0x02UL | (2UL << 8), AcerWmiProtocol.GpuMuxPayload(2));
        Assert.Equal(0x07UL | (1UL << 16), AcerWmiProtocol.CoolBoostWrite(true));
        Assert.Equal(0x07UL, AcerWmiProtocol.CoolBoostWrite(false));

        var rgb = AcerWmiProtocol.KeyboardZoneColor(3, 0x12, 0x34, 0x56);
        Assert.Equal(0x04UL, rgb & 0xFF);
        Assert.Equal((0x12, 0x34, 0x56), AcerWmiProtocol.KeyboardZoneAnswer(rgb));

        Assert.Equal(0x04UL | (0x0FUL << 8) | (20UL << 16), AcerWmiProtocol.UsbChargingPayload(true, 20));
        Assert.Equal(0x04UL | (0x1FUL << 8) | (10UL << 16), AcerWmiProtocol.UsbChargingPayload(false, 10));
        Assert.Equal(0x0BUL | ((ulong)PowerProfile.Performance << 8), AcerWmiProtocol.PowerModePayload(PowerProfile.Performance));
        Assert.Equal(1UL | (75UL << 8), AcerWmiProtocol.FanSpeedPayload(AcerWmiProtocol.CpuFanDevice, 75));
    }

    [Fact]
    public void AcerWmiManager_ModeWriteAccepted_UsesFirmwareStatus()
    {
        Assert.True(AcerWmiManager.ModeWriteAccepted(null));
        Assert.True(AcerWmiManager.ModeWriteAccepted(0));
        Assert.True(AcerWmiManager.ModeWriteAccepted(8));
        Assert.True(AcerWmiManager.ModeWriteAccepted(0x100));
        Assert.False(AcerWmiManager.ModeWriteAccepted(0xE1));
        Assert.False(AcerWmiManager.ModeWriteAccepted(0xFF));
        Assert.True(AcerWmiManager.ModeWriteAccepted(0x0108));
    }

    [Fact]
    public void BootLogo_MiscReplyValue_RequiresZeroStatus()
    {
        Assert.Null(BootLogo.MiscReplyValue(null));
        Assert.Null(BootLogo.MiscReplyValue(1));
        Assert.Null(BootLogo.MiscReplyValue(0x001));
        Assert.Null(BootLogo.MiscReplyValue(0xE1));
        Assert.Equal(0, BootLogo.MiscReplyValue(0));
        Assert.Equal(1, BootLogo.MiscReplyValue(0x100));
    }

    [Fact]
    public void BootLogo_MiscWriteAccepted_UsesFirmwareStatus()
    {
        Assert.True(BootLogo.MiscWriteAccepted(0));
        Assert.True(BootLogo.MiscWriteAccepted(8));
        Assert.True(BootLogo.MiscWriteAccepted(0x100));
        Assert.False(BootLogo.MiscWriteAccepted(null));
        Assert.False(BootLogo.MiscWriteAccepted(0x1));
        Assert.False(BootLogo.MiscWriteAccepted(0xE1));
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_Status1IsConfigurationOnly()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), 1, hasModeGetSetMethods: true);
        Assert.Equal(
            new[] { PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance },
            result.Profiles);
        Assert.True(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_ListedProfilesAreUnchanged()
    {
        var listed = new[]
        {
            PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Eco
        };
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            listed, 0x5300, hasModeGetSetMethods: true);
        Assert.Equal(listed, result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_NoAnswerUsesBaseline()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), null, hasModeGetSetMethods: true);
        Assert.Equal(
            new[] { PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance },
            result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_Status0UsesBaseline()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), 0, hasModeGetSetMethods: true);
        Assert.Equal(
            new[] { PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance },
            result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_MissingMethodsIsEmpty()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), 1, hasModeGetSetMethods: false);
        Assert.Empty(result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Theory]
    [InlineData(PowerProfile.Eco, true)]
    [InlineData(PowerProfile.Quiet, false)]
    [InlineData(PowerProfile.Balanced, false)]
    [InlineData(PowerProfile.Performance, false)]
    [InlineData(PowerProfile.Turbo, false)]
    public void FansLockedForMode_OnlyEcoLocksFans(PowerProfile profile, bool expected) =>
        Assert.Equal(expected, AcerWmiManager.FansLockedForMode(profile));

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(55, false)]
    public void IsMissingGpuTemp_TreatsNullAndZeroAsMissing(int? gpuTemp, bool expected) =>
        Assert.Equal(expected, AcerWmiManager.IsMissingGpuTemp(gpuTemp));

    [Fact]
    public void AcerWmiManager_CrossProcessMutex_FailsClosedOnTimeout()
    {
        var name = $@"Local\NitrousTestWmi_{Guid.NewGuid():N}";
        using var mutex = new Mutex(false, name);
        using var held = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var holder = new Thread(() =>
        {
            Assert.True(mutex.WaitOne(TimeSpan.FromSeconds(2)));
            try
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }) { IsBackground = true };
        holder.Start();

        Assert.True(held.Wait(TimeSpan.FromSeconds(2)));

        var ranWhileHeld = false;
        var acquiredWhileHeld = AcerWmiManager.TryWithCrossProcessMutex(
            mutex,
            TimeSpan.FromMilliseconds(50),
            () => { ranWhileHeld = true; });

        Assert.False(acquiredWhileHeld);
        Assert.False(ranWhileHeld);

        release.Set();
        Assert.True(holder.Join(TimeSpan.FromSeconds(2)));

        var ranAfterRelease = false;
        var acquiredAfterRelease = AcerWmiManager.TryWithCrossProcessMutex(
            mutex,
            TimeSpan.FromSeconds(1),
            () => { ranAfterRelease = true; });

        Assert.True(acquiredAfterRelease);
        Assert.True(ranAfterRelease);
    }

    [Fact]
    public void AcerWmiManager_CrossProcessMutex_RecoversFromAbandonedMutex()
    {
        var name = $@"Local\NitrousTestWmi_{Guid.NewGuid():N}";
        using var mutex = new Mutex(false, name);

        var abandoner = new Thread(() =>
        {
            Assert.True(mutex.WaitOne(TimeSpan.FromSeconds(2)));
        }) { IsBackground = true };
        abandoner.Start();
        Assert.True(abandoner.Join(TimeSpan.FromSeconds(2)));

        var ranFirst = false;
        var recovered = AcerWmiManager.TryWithCrossProcessMutex(
            mutex,
            TimeSpan.FromSeconds(1),
            () => { ranFirst = true; });

        Assert.True(recovered);
        Assert.True(ranFirst);

        var ranSecond = false;
        var reacquired = false;
        var checker = new Thread(() =>
        {
            reacquired = AcerWmiManager.TryWithCrossProcessMutex(
                mutex,
                TimeSpan.FromMilliseconds(200),
                () => { ranSecond = true; });
        }) { IsBackground = true };
        checker.Start();
        Assert.True(checker.Join(TimeSpan.FromSeconds(2)));

        Assert.True(reacquired);
        Assert.True(ranSecond);
    }

    [Fact]
    public void AcerWmiManager_CrossProcessMutex_SupportsReentrantNestingAndReleasesCleanly()
    {
        var name = $@"Local\NitrousTestWmi_{Guid.NewGuid():N}";
        using var mutex = new Mutex(false, name);

        var outerRan = false;
        var innerRan = false;
        var outerOk = AcerWmiManager.TryWithCrossProcessMutex(mutex, TimeSpan.FromSeconds(1), () =>
        {
            outerRan = true;
            var innerOk = AcerWmiManager.TryWithCrossProcessMutex(mutex, TimeSpan.FromMilliseconds(50), () =>
            {
                innerRan = true;
            });
            Assert.True(innerOk);
        });

        Assert.True(outerOk);
        Assert.True(outerRan);
        Assert.True(innerRan);

        var otherThreadAcquired = false;
        var checker = new Thread(() =>
        {
            otherThreadAcquired = AcerWmiManager.TryWithCrossProcessMutex(
                mutex,
                TimeSpan.FromMilliseconds(200),
                () => { });
        }) { IsBackground = true };
        checker.Start();
        Assert.True(checker.Join(TimeSpan.FromSeconds(2)));

        Assert.True(otherThreadAcquired);
    }
}
