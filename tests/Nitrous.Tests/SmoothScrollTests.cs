using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Nitrous.Localization;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

/// <summary>
/// Unit tests ported from Argus's <c>src-gpui/tests/wheel_glide.rs</c> and
/// <c>vendor/gpui_platform_windows/src/wheel_pages.rs</c>, plus Nitrous-specific precision touchpad,
/// layout-scale, and dynamic maxOffset invariants.
/// </summary>
public sealed class SmoothScrollTests
{
    private static (double Position, double Velocity) SummedNotchesAt(double[] notches, double t)
    {
        var position = 0.0;
        var velocity = 0.0;
        foreach (var at in notches)
        {
            if (at > t)
                continue;

            var (progress, motion) = SmoothScrollMath.EvaluateProgress(
                ScrollCurveMode.Spring,
                ScrollMotion.Rest,
                double.PositiveInfinity,
                t - at);
            position += 100.0 * progress;
            velocity += 100.0 * motion.Rate;
        }

        return (position, velocity);
    }

    [Fact]
    public void SpringDurationBarelyGrowsWithDistance()
    {
        double Duration(double distance, double layoutScale = 1.0) =>
            SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, distance, ScrollMotion.Rest, layoutScale);

        var singleNotch = Duration(100.0);
        Assert.InRange(singleNotch, 0.16, 0.18);
        Assert.Equal(singleNotch, Duration(-100.0));

        var tenNotches = Duration(1000.0);
        Assert.InRange(tenNotches, 0.20, 0.23);

        Assert.True(Duration(100_000.0) < 0.35);
        Assert.Equal(SmoothScrollMath.SpringLongestSeconds, Duration(1e12));
        Assert.Equal(0.0, Duration(0.4));

        // Layout-scale invariance: 80 local units at 1.25x == 100 screen DIPs at 1.0x.
        Assert.True(Math.Abs(Duration(80.0, 1.25) - singleNotch) < 1e-9);
    }

    [Fact]
    public void ImmediateCurveEndsImmediately()
    {
        foreach (var distance in new[] { 0.4, 100.0, -100.0, 1e6 })
            Assert.Equal(0.0, SmoothScrollMath.ComputeDuration(ScrollCurveMode.Immediate, distance, ScrollMotion.Rest));

        var moving = new ScrollMotion(12.0, -300.0);
        Assert.Equal(0.0, SmoothScrollMath.ComputeDuration(ScrollCurveMode.Immediate, 100.0, moving));

        var (progress, endMotion) = SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Immediate, moving, 0.0, 0.0);
        Assert.Equal(1.0, progress);
        Assert.Equal(ScrollMotion.Rest, endMotion);
    }

    [Fact]
    public void SingleNotchStartsWithoutJoltAndEasesOut()
    {
        (double Progress, ScrollMotion Motion) At(double t) =>
            SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, ScrollMotion.Rest, double.PositiveInfinity, t);

        var (p0, m0) = At(0.0);
        Assert.Equal(0.0, p0, precision: 12);
        Assert.Equal(0.0, m0.Rate, precision: 12);
        Assert.Equal(0.0, m0.Accel, precision: 12);

        Assert.InRange(At(0.016).Progress, 0.05, 0.07);

        var peak = At(2.0 / SmoothScrollMath.SpringOmega).Motion.Rate;
        Assert.InRange(peak, 14.5, 15.5);
        Assert.True(At(0.02).Motion.Rate < peak && At(0.06).Motion.Rate < peak);

        Assert.InRange(At(0.049).Progress, 0.47, 0.53);
        Assert.True(At(0.155).Progress > 0.99);
    }

    [Fact]
    public void SpringRisesMonotonicallyWithCarriedMotion()
    {
        var (p, v) = SummedNotchesAt([0.0], 0.025);
        var (_, baseMotion) = SmoothScrollMath.EvaluateProgress(
            ScrollCurveMode.Spring, ScrollMotion.Rest, double.PositiveInfinity, 0.025);
        var carried = new ScrollMotion(v / (200.0 - p), 100.0 * baseMotion.Accel / (200.0 - p));
        var decelerating = new ScrollMotion(3.0, -200.0);

        foreach (var motion in new[] { ScrollMotion.Rest, carried, decelerating })
        {
            var duration = SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, 100.0, motion);
            Assert.Equal(0.0, SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, motion, duration, 0.0).Progress);
            Assert.Equal(1.0, SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, motion, duration, duration).Progress);

            var prev = 0.0;
            for (var step = 0; step <= 400; step++)
            {
                var t = duration * step / 400.0;
                var (y, at) = SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, motion, duration, t);
                Assert.True(y + 1e-5 >= prev && y <= 1.0, $"Non-monotonic or overshoot at t={t}: {y} after {prev}");
                Assert.True(at.Rate >= -1e-3, $"Reversed velocity at t={t}: {at.Rate}");
                prev = y;
            }
        }
    }

    [Fact]
    public void SpringPreservesExactInitialVelocityAndAcceleration()
    {
        var motion = new ScrollMotion(4.0, -150.0);
        var (_, start) = SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, motion, 1.0, 0.0);
        Assert.True(Math.Abs(start.Rate - 4.0) < 1e-6);
        Assert.True(Math.Abs(start.Accel + 150.0) < 1e-4);
    }

    [Fact]
    public void MidGlideNotchAddsOwnMotionLinearly()
    {
        const double turn = 0.03;
        var (p, v) = SummedNotchesAt([0.0], turn);
        var (_, baseMotion) = SmoothScrollMath.EvaluateProgress(
            ScrollCurveMode.Spring, ScrollMotion.Rest, double.PositiveInfinity, turn);
        var distance = 200.0 - p;
        var carried = new ScrollMotion(v / distance, 100.0 * baseMotion.Accel / distance);
        var duration = SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, distance, carried);

        for (var step = 0; step <= 60; step++)
        {
            var t = turn + 0.005 * step;
            var chained = p + distance * SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, carried, duration, t - turn).Progress;
            var (summed, _) = SummedNotchesAt([0.0, turn], t);
            Assert.True(Math.Abs(chained - summed) < 0.5, $"at t={t}: chained={chained}, summed={summed}");
        }
    }

    [Fact]
    public void ContinuousWheelTurningMaintainsEvenSpeedAndStopsPromptly()
    {
        var notches = new double[20];
        for (var i = 0; i < notches.Length; i++)
            notches[i] = 0.03 * i;

        var last = notches[^1];
        var low = double.MaxValue;
        var high = double.MinValue;
        for (var ms = 0; ms < 30; ms++)
        {
            var (_, v) = SummedNotchesAt(notches, last - 0.03 + ms / 1000.0);
            low = Math.Min(low, v);
            high = Math.Max(high, v);
        }

        Assert.True(high / low < 1.1, $"Speed variation too large: {low}..{high} px/s");

        var (end, _) = SummedNotchesAt(notches, last + 0.2);
        Assert.True(2000.0 - end < 1.0, $"Left {2000.0 - end} px short 200 ms after last notch");
    }

    [Fact]
    public void MidFlightReversalDropsWindupAndMovesMonotonicallyWithoutWhip()
    {
        var glide = new SmoothScrollGlide();
        const double maxOffset = 30_000.0;
        const double layoutScale = 1.0;
        const double deviceScale = 1.25;
        var now = 0.0;

        for (var round = 0; round < 8; round++)
        {
            for (var n = 0; n < 4; n++)
            {
                var current = glide.IsActive ? glide.Written : 0.0;
                var baseOffset = glide.StepFrom(current, 100.0);
                glide.GlideTo(current, Math.Clamp(baseOffset + 100.0, 0.0, maxOffset), now, ScrollCurveMode.Spring);
            }

            now += 0.006;
            glide.Advance(now, maxOffset, layoutScale, deviceScale);
        }

        var atTurn = glide.Written;
        var windupBefore = glide.To;
        Assert.True(windupBefore > atTurn + 500.0, $"Expected downward windup: atTurn={atTurn}, to={windupBefore}");

        // Reverse one notch upward: unconsumed downward wind-up is discarded immediately.
        var reverseBase = glide.StepFrom(atTurn, -100.0);
        var reversedTarget = Math.Clamp(reverseBase - 100.0, 0.0, maxOffset);
        Assert.True(reversedTarget < atTurn);
        glide.GlideTo(atTurn, reversedTarget, now, ScrollCurveMode.Spring);

        var prev = atTurn;
        for (var i = 0; i < 12; i++)
        {
            now += 0.006;
            var step = glide.Advance(now, maxOffset, layoutScale, deviceScale);
            Assert.True(
                step.Offset <= prev + 0.01 && step.Offset >= reversedTarget - 1.0,
                $"Reversal whipped or overshot: prev={prev}, now={step.Offset}, target={reversedTarget}");
            prev = step.Offset;
        }
    }

    [Theory]
    [InlineData(1.5, 254.0, 50.0)]
    [InlineData(1.5625, 253.0, 50.0)]
    public void FractionalScaleBottomEdgeLeavesSmoothlyAndLandsExactly(
        double deviceScale,
        double contentPixels,
        double viewportHeight)
    {
        var maxOffset = (contentPixels / deviceScale) - viewportHeight;
        Assert.True(maxOffset > 10.0);

        // Leave upward from the bottom edge: first tiny steps snap past maxOffset and must NOT end early.
        var glide = new SmoothScrollGlide();
        var now = 0.0;
        var targetUp = Math.Max(0.0, maxOffset - 100.0);
        glide.GlideTo(maxOffset, targetUp, now, ScrollCurveMode.Spring);

        for (var frame = 0; frame < 3; frame++)
        {
            now += 0.004;
            var step = glide.Advance(now, maxOffset, 1.0, deviceScale);
            Assert.True(step.Offset <= maxOffset, $"Step {step.Offset} exceeded maxOffset {maxOffset}");
            Assert.False(step.Ended, "Glide stopped prematurely while leaving fractional bottom edge");
        }

        now += 0.45;
        var finalUp = glide.Advance(now, maxOffset, 1.0, deviceScale);
        Assert.True(finalUp.Ended);
        Assert.True(Math.Abs(finalUp.Offset - targetUp) < 1.0,
            $"Ended at {finalUp.Offset}, expected near {targetUp}");

        // Scroll downward to the bottom edge: must land on exact maxOffset without snapping short.
        var down = new SmoothScrollGlide();
        now = 1.0;
        down.GlideTo(0.0, maxOffset, now, ScrollCurveMode.Spring);
        now += 0.5;
        var finalDown = down.Advance(now, maxOffset, 1.0, deviceScale);
        Assert.True(finalDown.Ended);
        Assert.Equal(maxOffset, finalDown.Offset);
    }

    [Fact]
    public void PagingDownAndBackUpReturnsToTopAtFractionalScale()
    {
        const double deviceScale = 1.25;
        var viewportHeight = 251.0 / deviceScale;
        var pageStep = SmoothScrollMath.ComputePageStep(viewportHeight, deviceScale);
        Assert.True(Math.Abs(pageStep - (219.0 / deviceScale)) < 1e-9, $"Unexpected pageStep: {pageStep}");

        const double maxOffset = 2000.0;
        var glide = new SmoothScrollGlide();
        var now = 0.0;

        glide.GlideTo(0.0, pageStep, now, ScrollCurveMode.Spring);
        now += 0.5;
        var s1 = glide.Advance(now, maxOffset, 1.0, deviceScale);

        glide.GlideTo(s1.Offset, s1.Offset + pageStep, now, ScrollCurveMode.Spring);
        now += 0.5;
        var s2 = glide.Advance(now, maxOffset, 1.0, deviceScale);
        Assert.True(Math.Abs(s2.Offset - 2.0 * pageStep) < 1e-9);

        glide.GlideTo(s2.Offset, Math.Max(0.0, s2.Offset - 2.0 * pageStep), now, ScrollCurveMode.Spring);
        now += 0.5;
        var top = glide.Advance(now, maxOffset, 1.0, deviceScale);
        Assert.True(top.Ended);
        Assert.Equal(0.0, top.Offset);
    }

    [Fact]
    public void WheelStepScalesProportionallyAndHandlesPageAndZeroModes()
    {
        // Standard 1-notch down (delta = -120) at 3 lines, 1.0x layout scale -> +100 DIPs.
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(-120, 3, 600, 1.0, 1.0) - 100.0) < 1e-9);
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(120, 3, 600, 1.0, 1.0) + 100.0) < 1e-9);

        // Coalesced double notch (-240) -> +200 DIPs; high-res 1/8 detent (-15) -> +12.5 DIPs.
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(-240, 3, 600, 1.0, 1.0) - 200.0) < 1e-9);
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(-15, 3, 600, 1.0, 1.0) - 12.5) < 1e-9);

        // Layout scale 1.25x (DesktopDashboard base scale) -> 80 local units = 100 screen DIPs.
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(-120, 3, 600, 1.25, 1.25) - 80.0) < 1e-9);

        // WHEEL_PAGESCROLL (-1) -> 0.875 * viewportHeight (floored to device px).
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(-120, -1, 400, 1.0, 1.0) - 350.0) < 1e-9);
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(60, -1, 400, 1.0, 1.0) + 175.0) < 1e-9);

        // Disabled wheel (0 lines) or zero delta -> 0.
        Assert.Equal(0.0, SmoothScrollMath.ComputeWheelStep(-120, 0, 600, 1.0, 1.0));
        Assert.Equal(0.0, SmoothScrollMath.ComputeWheelStep(0, 3, 600, 1.0, 1.0));

        // Small viewport cap: single notch never jumps more than one page step (87.5 floored to 87 device px).
        Assert.True(Math.Abs(SmoothScrollMath.ComputeWheelStep(-120, 10, 100, 1.0, 1.0) - 87.0) < 1e-9);
    }

    [Fact]
    public void WheelInputClassifierHandlesMouseHighResAndPrecisionTouchpad()
    {
        var classifier = new WheelInputClassifier();

        Assert.Equal(WheelInputKind.Notch, classifier.Classify(-120, 0.0));
        Assert.Equal(WheelInputKind.Notch, classifier.Classify(120, 0.05));
        Assert.Equal(WheelInputKind.Notch, classifier.Classify(-15, 0.10));
        Assert.Equal(WheelInputKind.Notch, classifier.Classify(30, 0.15));

        // Arbitrary touchpad delta switches to Precision and latches for 250 ms.
        Assert.Equal(WheelInputKind.Precision, classifier.Classify(-7, 1.0));
        Assert.Equal(WheelInputKind.Precision, classifier.Classify(-15, 1.1));
        Assert.Equal(WheelInputKind.Precision, classifier.Classify(-120, 1.2));

        // After > 250 ms silence, discrete notches classify as Notch again.
        Assert.Equal(WheelInputKind.Notch, classifier.Classify(-120, 1.5));
    }

    [Fact]
    public void DynamicMaxOffsetShrinkMidGlideReclampsCleanly()
    {
        var glide = new SmoothScrollGlide();
        var now = 0.0;
        glide.GlideTo(0.0, 800.0, now, ScrollCurveMode.Spring);

        now += 0.03;
        var mid = glide.Advance(now, 1000.0, 1.0, 1.0);
        Assert.False(mid.Ended);
        Assert.True(mid.Offset > 0.0 && mid.Offset < 800.0);

        // Content shrinks so maxOffset is now 400.
        now += 0.02;
        var reclamped = glide.Advance(now, 400.0, 1.0, 1.0);
        Assert.True(reclamped.Offset <= 400.0);
        Assert.True(glide.To <= 400.0);

        now += 0.45;
        var final = glide.Advance(now, 400.0, 1.0, 1.0);
        Assert.True(final.Ended);
        Assert.Equal(400.0, final.Offset);
    }

    private static XDocument LoadEmbeddedXaml(string resourceName)
    {
        using var stream = typeof(SmoothScrollTests).Assembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    [Fact]
    public void SmoothScrollPresetsHaveExpectedOrderedSettleTimesAndStayMonotonic()
    {
        var snappyOmega = SmoothScrollMath.OmegaFor(SmoothScrollMode.Snappy);
        var smoothOmega = SmoothScrollMath.OmegaFor(SmoothScrollMode.Smooth);
        var gentleOmega = SmoothScrollMath.OmegaFor(SmoothScrollMode.Gentle);

        var snappy = SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, 100.0, ScrollMotion.Rest, 1.0, snappyOmega);
        var smooth = SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, 100.0, ScrollMotion.Rest, 1.0, smoothOmega);
        var gentle = SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, 100.0, ScrollMotion.Rest, 1.0, gentleOmega);

        Assert.InRange(snappy, 0.11, 0.125);
        Assert.InRange(smooth, 0.16, 0.18);
        Assert.InRange(gentle, 0.235, 0.255);
        Assert.True(snappy < smooth && smooth < gentle, $"Expected Snappy < Smooth < Gentle: {snappy}, {smooth}, {gentle}");

        var gentleHuge = SmoothScrollMath.ComputeDuration(ScrollCurveMode.Spring, 100_000.0, ScrollMotion.Rest, 1.0, gentleOmega);
        Assert.True(gentleHuge < 0.50 && gentleHuge < SmoothScrollMath.GentleLongestSeconds,
            $"Gentle 100,000 px took {gentleHuge} s");

        foreach (var (omega, duration) in new[] { (snappyOmega, snappy), (smoothOmega, smooth), (gentleOmega, gentle) })
        {
            var prev = 0.0;
            for (var step = 0; step <= 200; step++)
            {
                var t = duration * step / 200.0;
                var (y, at) = SmoothScrollMath.EvaluateProgress(ScrollCurveMode.Spring, ScrollMotion.Rest, duration, t, omega);
                Assert.True(y + 1e-5 >= prev && y <= 1.0, $"Non-monotonic or overshoot for omega={omega} at t={t}: {y} after {prev}");
                Assert.True(at.Rate >= -1e-3, $"Reversed velocity for omega={omega} at t={t}: {at.Rate}");
                prev = y;
            }
        }
    }

    [Theory]
    [InlineData("smooth", nameof(SmoothScrollMode.Smooth))]
    [InlineData("Smooth", nameof(SmoothScrollMode.Smooth))]
    [InlineData("default", nameof(SmoothScrollMode.Smooth))]
    [InlineData("snappy", nameof(SmoothScrollMode.Snappy))]
    [InlineData("fast", nameof(SmoothScrollMode.Snappy))]
    [InlineData("crisp", nameof(SmoothScrollMode.Snappy))]
    [InlineData("gentle", nameof(SmoothScrollMode.Gentle))]
    [InlineData("soft", nameof(SmoothScrollMode.Gentle))]
    [InlineData("slow", nameof(SmoothScrollMode.Gentle))]
    [InlineData("off", nameof(SmoothScrollMode.Off))]
    [InlineData("none", nameof(SmoothScrollMode.Off))]
    [InlineData("false", nameof(SmoothScrollMode.Off))]
    [InlineData("0", nameof(SmoothScrollMode.Off))]
    [InlineData("unknown-value", nameof(SmoothScrollMode.Smooth))]
    [InlineData(null, nameof(SmoothScrollMode.Smooth))]
    public void SmoothScrollSettingsParseHandlesAllModesAndAliases(string? raw, string expected)
    {
        Assert.Equal(Enum.Parse<SmoothScrollMode>(expected), SmoothScrollSettings.Parse(raw));
    }

    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml", "SmoothScrollBox")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml", "ThemeSmoothScrollBox")]
    public void SmoothScrollSelectorAppearsExactlyOnce(string resource, string expectedName)
    {
        var doc = LoadEmbeddedXaml(resource);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "TextBlock" &&
            ((string?)e.Attribute("Text") ?? "").Contains("S0676"));

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "ComboBox" &&
            (string?)e.Attribute(xaml + "Name") == expectedName);
    }

    [Fact]
    public void SmoothScrollLocalizationKeysResolve()
    {
        Assert.Equal("Smooth scrolling", Loc.X("S0676"));
        var tip = Loc.X("S0677");
        Assert.False(string.IsNullOrWhiteSpace(tip));
        Assert.NotEqual("S0677", tip);
    }
}
