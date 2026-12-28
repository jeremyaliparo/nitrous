using System;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class ChargeOnceTests
{
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void EffectiveLimitEnabled_ReleasesLimitOnlyWhileChargeOnceActive(
        bool configuredLimit, bool chargeOnceActive, bool expected)
    {
        Assert.Equal(expected, ChargeOnce.EffectiveLimitEnabled(configuredLimit, chargeOnceActive));
    }

    // Expected values are named as strings: the enums are internal, so a public test
    // method cannot take them as parameters (CS0051).
    [Theory]
    [InlineData(false, true, 100, "None")]
    [InlineData(true, false, 50, "ClearWithoutWrite")]
    [InlineData(true, false, 100, "ClearWithoutWrite")]
    [InlineData(true, true, 99, "None")]
    [InlineData(true, true, 100, "RestoreLimit")]
    [InlineData(true, true, -1, "None")]
    [InlineData(false, false, 0, "None")]
    public void Decide_MatchesChargeOnceState(
        bool active, bool limitOn, int batteryPercent, string expected)
    {
        Assert.Equal(
            Enum.Parse<ChargeOnce.EvaluateDecision>(expected),
            ChargeOnce.Decide(active, limitOn, batteryPercent));
    }

    [Theory]
    [InlineData(false, false, 50, true, false, "LimitOff")]
    [InlineData(true, true, 50, true, false, "AlreadyActive")]
    [InlineData(true, false, 50, true, true, "CalibrationActive")]
    [InlineData(true, false, 50, false, false, "NotOnAc")]
    [InlineData(true, false, -1, true, false, "BatteryUnavailable")]
    [InlineData(true, false, 100, true, false, "AlreadyFull")]
    [InlineData(true, false, 99, true, false, "Started")]
    [InlineData(true, false, 0, true, false, "Started")]
    // Ordering: limit off beats everything, already-active beats calibration, calibration beats AC.
    [InlineData(false, true, 100, false, true, "LimitOff")]
    [InlineData(true, true, 50, false, true, "AlreadyActive")]
    [InlineData(true, false, 110, false, true, "CalibrationActive")]
    public void ValidateStart_AppliesChecksInOrder(
        bool limitOn, bool active, int batteryPercent, bool onAc, bool calibrationActive,
        string expected)
    {
        Assert.Equal(
            Enum.Parse<ChargeOnce.StartResult>(expected),
            ChargeOnce.ValidateStart(limitOn, active, batteryPercent, onAc, calibrationActive));
    }

    [Theory]
    [InlineData("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1", true)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("A7AD8041-B45A-4CAE-87A3-EECBB468A9E2", false)]
    public void IsBatterySetting_MatchesBatteryPercentageGuid(string guidText, bool expected)
    {
        Assert.Equal(expected, BatteryPowerWatcher.IsBatterySetting(Guid.Parse(guidText)));
    }
}
