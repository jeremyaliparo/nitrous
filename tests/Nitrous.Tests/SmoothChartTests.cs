using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using Nitrous.Localization;
using Nitrous.Ui.Charts;
using Nitrous.Ui.Controls;
using Xunit;

using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

public sealed class SmoothChartTests
{
    private static long MsToTicks(double ms) =>
        (long)Math.Round(ms * Stopwatch.Frequency / 1000.0);

    // --- ChartCurveMath -------------------------------------------------------------------------

    [Fact]
    public void MonotoneCubic_NeverOvershootsStepOrSpike()
    {
        var run = new ChartSamplePoint[]
        {
            new(0, 20),
            new(2000, 20),
            new(4000, 90),
            new(6000, 90),
            new(8000, 30),
            new(10000, 30)
        };

        for (var seg = 0; seg < run.Length - 1; seg++)
        {
            var lo = Math.Min(run[seg].Value, run[seg + 1].Value);
            var hi = Math.Max(run[seg].Value, run[seg + 1].Value);
            for (var k = 0; k <= 20; k++)
            {
                var t = run[seg].TimeMs + ((run[seg + 1].TimeMs - run[seg].TimeMs) * (k / 20.0));
                var v = ChartCurveMath.EvaluateAt(run, t);
                Assert.True(v >= lo - 1e-9 && v <= hi + 1e-9,
                    $"Overshoot at t={t}: {v} outside [{lo}, {hi}]");
            }
        }
    }

    [Fact]
    public void EvaluateAtRuns_SplitsOnGapsAndMatchesClippedCubics()
    {
        var raw = new (double T, double? V)[]
        {
            (0, 40),
            (2000, 55),
            (4000, 72),
            (6000, 61),
            (25000, 48), // > 12 s gap
            (27000, 66),
            (29000, 70)
        };

        var runs = ChartCurveMath.SplitRuns(raw, s => s.T, s => s.V, maxGapMs: 12_000);
        Assert.Equal(2, runs.Length);
        Assert.Equal(4, runs[0].Length);
        Assert.Equal(3, runs[1].Length);

        // Inside gap must return NaN.
        Assert.True(double.IsNaN(ChartCurveMath.EvaluateAtRuns(runs, 15_000)));

        // EvaluateAt must match the exact Y produced by BuildClippedCubics on the first run.
        var cubics = new List<ChartCubic>();
        const double plotW = 600.0;
        const double plotH = 120.0;
        const double stroke = 1.5;
        const double minV = 20.0;
        const double maxV = 100.0;
        ChartCurveMath.BuildClippedCubics(
            runs[0], clipStartMs: 0, clipEndMs: 6000,
            geometryStartMs: 0, spanMs: 30_000,
            plotWidth: plotW, leftDip: 0,
            minValue: minV, maxValue: maxV,
            plotHeight: plotH, strokeWidth: stroke,
            output: cubics);

        Assert.Equal(3, cubics.Count);
        var usable = plotH - (stroke * 0.5);
        for (var i = 0; i < cubics.Count; i++)
        {
            var midTime = (runs[0][i].TimeMs + runs[0][i + 1].TimeMs) * 0.5;
            var expectedV = ChartCurveMath.EvaluateAtRuns(runs, midTime);
            var expectedY = plotH - (((expectedV - minV) / (maxV - minV)) * usable);
            var (_, cubicY) = cubics[i].Evaluate(0.5);
            Assert.Equal(expectedY, cubicY, precision: 6);
        }
    }

    [Fact]
    public void UniformTangents_StayMonotone()
    {
        double[] ys = [10, 10, 90, 90, 20, 20];
        Span<double> tangents = stackalloc double[ys.Length];
        ChartCurveMath.ComputeUniformTangents(ys, tangents);

        // Flat segments must yield zero tangents on both ends.
        Assert.Equal(0.0, tangents[0], 9);
        Assert.Equal(0.0, tangents[1], 9);
        Assert.Equal(0.0, tangents[2], 9);
        Assert.Equal(0.0, tangents[3], 9);
    }

    // --- ChartMotionClock (Argus motion.rs parity) ----------------------------------------------

    [Fact]
    public void MotionClock_ReceiptBurstsDoNotStepBackwardOrCompressTime()
    {
        var t0 = Stopwatch.GetTimestamp();
        var clock = new ChartMotionClock(ChartMotionMode.Smooth)
        {
            LagIntervals = 2.0,
            LagSlackMs = 250.0
        };

        // Pre-warmed history (oldest 60 s ago) -> full lag active immediately.
        clock.Accept(latestSampleMs: 100_000, intervalMs: 1000, oldestSampleMs: 40_000, nowTicks: t0, wallNowMs: 100_000);
        var t1 = t0 + MsToTicks(2200);
        clock.Accept(latestSampleMs: 101_000, intervalMs: 1000, oldestSampleMs: 40_000, nowTicks: t1, wallNowMs: 102_200);
        var before = clock.EndMs(t1);

        var t2 = t0 + MsToTicks(2201);
        clock.Accept(latestSampleMs: 102_000, intervalMs: 1000, oldestSampleMs: 40_000, nowTicks: t2, wallNowMs: 102_201);
        var after = clock.EndMs(t2);

        Assert.InRange(after - before, 0.9, 1.1);
    }

    [Fact]
    public void MotionClock_StaleSourcesStopAndClockRebasesCleanly()
    {
        var t0 = Stopwatch.GetTimestamp();
        var clock = new ChartMotionClock(ChartMotionMode.Smooth)
        {
            LagIntervals = 2.0,
            LagSlackMs = 250.0
        };

        clock.Accept(100_000, 1000, 40_000, t0, 100_000);
        Assert.True(clock.IsMoving(t0));

        // 30 seconds later with no new samples: clamped at latest, no longer moving.
        var stale = t0 + MsToTicks(30_000);
        Assert.Equal(100_000, clock.EndMs(stale), 3);
        Assert.False(clock.IsMoving(stale));

        // Clock jumped backwards (e.g. reset/new stream): rebases cleanly.
        var rebase = t0 + MsToTicks(31_000);
        clock.Accept(50_000, 1000, 10_000, rebase, 50_000);
        Assert.Equal(50_000 - 2250.0, clock.EndMs(rebase), 3);
    }

    [Fact]
    public void MotionClock_ColdStartRampsMonotonicallyWithoutBackwardJump()
    {
        var t0 = Stopwatch.GetTimestamp();
        var clock = new ChartMotionClock(ChartMotionMode.Balanced);
        clock.Accept(latestSampleMs: 10_000, intervalMs: 2000, oldestSampleMs: 10_000, nowTicks: t0, wallNowMs: 10_000);

        var prev = clock.EndMs(t0);
        for (var step = 1; step <= 12; step++)
        {
            var ms = step * 1000.0;
            var ticks = t0 + MsToTicks(ms);
            if (step % 2 == 0)
                clock.Accept(10_000 + ms, 2000, 10_000, ticks, 10_000 + ms);

            var cur = clock.EndMs(ticks);
            Assert.True(cur >= prev - 1e-6, $"Clock moved backwards at +{ms} ms: {cur} < {prev}");
            prev = cur;
        }
    }

    [Fact]
    public void MotionClock_PowerSavingQuantizesToPhysicalPixels()
    {
        var t0 = Stopwatch.GetTimestamp();
        var clock = new ChartMotionClock(ChartMotionMode.PowerSaving);
        clock.Accept(120_000, 2000, 0, t0, 120_000);

        var end = clock.PeekEndMs(t0);
        var q = ChartMotionClock.QuantizeToPixel(end, geometryStartMs: 0, spanMs: 120_000, physicalWidthPx: 600);
        // Step is 120,000 / 600 = 200 ms per pixel.
        Assert.Equal(0.0, q % 200.0, 6);

        var delay = clock.NextPixelDelayMs(t0, geometryStartMs: 0, spanMs: 120_000, physicalWidthPx: 600, lastPaintedQuantizedEndMs: q);
        Assert.NotNull(delay);
        Assert.InRange(delay!.Value, 1.0, 200.5);
    }

    [Fact]
    public void MotionClock_OffModeReturnsLatestImmediately()
    {
        var t0 = Stopwatch.GetTimestamp();
        var clock = new ChartMotionClock(ChartMotionMode.Off);
        clock.Accept(120_000, 2000, 0, t0, 120_000);

        Assert.Equal(120_000, clock.EndMs(t0), 6);
        Assert.False(clock.IsMoving(t0));
    }

    // --- ChartScaleTransition (Argus Rescale parity) --------------------------------------------

    [Fact]
    public void ScaleTransition_ZeroBasedUsesGeometricCubicEaseOut()
    {
        var t0 = Stopwatch.GetTimestamp();
        var scale = new ChartScaleTransition();
        scale.Snap(0, 50);
        scale.SetTarget(0, 100, animate: true, nowTicks: t0);

        Assert.True(scale.IsActive(t0));

        // Halfway through 420 ms: eased = 1 - 0.5^3 = 0.875, geometric = 50 * 2^0.875.
        var mid = t0 + MsToTicks(210);
        var (minMid, maxMid) = scale.CurrentRange(mid);
        Assert.Equal(0.0, minMid, 6);
        Assert.Equal(50.0 * Math.Pow(2.0, 0.875), maxMid, 3);

        // After 420 ms: settled at target.
        var done = t0 + MsToTicks(430);
        Assert.False(scale.IsActive(done));
        var (_, maxDone) = scale.CurrentRange(done);
        Assert.Equal(100.0, maxDone, 6);
    }

    [Fact]
    public void ScaleTransition_FloatingRangeAffineTransformMatchesValueToScreenY()
    {
        var t0 = Stopwatch.GetTimestamp();
        var scale = new ChartScaleTransition();
        scale.Snap(40, 80);
        scale.SetTarget(35, 95, animate: true, nowTicks: t0);

        var tMid = t0 + MsToTicks(150);
        const double height = 132.0;
        const double stroke = 1.5;
        var usable = height - (stroke * 0.5);

        var (sy, ty) = scale.ComputeTransform(drawnMin: 40, drawnMax: 80, plotHeight: height, strokeWidth: stroke, nowTicks: tMid);

        foreach (var v in new[] { 40.0, 52.5, 65.0, 80.0 })
        {
            var yDrawn = height - (((v - 40.0) / 40.0) * usable);
            var yTransformed = (yDrawn * sy) + ty;
            var yDirect = scale.ValueToScreenY(v, height, stroke, tMid);
            Assert.Equal(yDirect, yTransformed, precision: 6);
        }
    }

    // --- ChartRasterizer (Argus geometry.rs / raster.rs parity) ---------------------------------

    [Fact]
    public void Rasterizer_SubTexelPhaseLockShiftsByExactIntegerTexels()
    {
        var pointsA = new ChartSamplePoint[20];
        var pointsB = new ChartSamplePoint[20];
        for (var i = 0; i < 20; i++)
        {
            pointsA[i] = new ChartSamplePoint(i * 2000.0, 40 + ((i * 17) % 35));
            pointsB[i] = new ChartSamplePoint((i + 1) * 2000.0, 40 + (((i + 1) * 17) % 35));
        }

        ChartRasterizer.RasterRequest MakeReq(ChartSamplePoint[] pts, double geomStart) => new(
            ScaleGroup: 0,
            Series:
            [
                new ChartSeriesSnapshot
                {
                    ColorSlot = 0, ScaleGroup = 0, Runs = [pts],
                    Min = 20, Max = 100, FillOpacity = 0.2, Visible = true, ContentKey = 1
                }
            ],
            GeometryStartMs: geomStart,
            SpanMs: 120_000,
            IntervalMs: 2000,
            DrawnMin: 20,
            DrawnMax: 100,
            PlotWidth: 337.0,
            PlotHeight: 60.0,
            DpiScale: 1.25,
            StrokeWidth: 1.5,
            PrimaryColor: Color.FromRgb(0x38, 0xBD, 0xF8),
            SecondaryColor: Colors.Transparent,
            ContentKey: 1,
            RevisionKey: 1);

        var reqA = MakeReq(pointsA, geomStart: 0.0);
        var reqB = MakeReq(pointsB, geomStart: 2000.0);

        Assert.True(ChartRasterizer.TryComputeLayout(reqA, out _, out _, out var leftA, out _, out _, out var densA));
        Assert.True(ChartRasterizer.TryComputeLayout(reqB, out _, out _, out var leftB, out _, out _, out var densB));
        Assert.Equal(densA, densB, 6);

        // Compute texture X column of the same timestamp (t = 10,000 ms) in both rasters.
        double TexelColumn(double geomStart, double leftDip, double t) =>
            (((t - geomStart) / 120_000.0 * 337.0) - leftDip) * densA;

        var shift = TexelColumn(0.0, leftA, 10_000.0) - TexelColumn(2000.0, leftB, 10_000.0);
        Assert.True(Math.Abs(shift - Math.Round(shift)) < 1e-4,
            $"Sub-texel phase drifted by {shift - Math.Round(shift)} texels");
    }

    [Fact]
    public void Rasterizer_DistantSamplesClipBeforeBitmapAllocationAndLeaveGapsTransparent()
    {
        const double jump = 731_339_910.0;
        var run = new ChartSamplePoint[]
        {
            new(0, 10),
            new(jump, 80)
        };

        var req = new ChartRasterizer.RasterRequest(
            ScaleGroup: 0,
            Series:
            [
                new ChartSeriesSnapshot
                {
                    ColorSlot = 0, ScaleGroup = 0, Runs = [run],
                    Min = 0, Max = 100, FillOpacity = 0.2, Visible = true, ContentKey = 1
                }
            ],
            GeometryStartMs: jump - 60_000,
            SpanMs: 60_000,
            IntervalMs: 2000,
            DrawnMin: 0,
            DrawnMax: 100,
            PlotWidth: 200,
            PlotHeight: 50,
            DpiScale: 1.0,
            StrokeWidth: 1.5,
            PrimaryColor: Color.FromRgb(0x38, 0xBD, 0xF8),
            SecondaryColor: Colors.Transparent,
            ContentKey: 1,
            RevisionKey: 1);

        Assert.True(ChartRasterizer.TryComputeLayout(req, out _, out _, out _, out var w, out var h, out _));
        Assert.True(w <= 600 && h <= 120, $"Oversized raster {w}x{h} for distant predecessor");

        var layer = ChartRasterizer.Rasterize(req, CancellationToken.None);
        Assert.NotNull(layer);
        Assert.True(layer!.Image.IsFrozen);
        Assert.Equal(PixelFormats.Pbgra32, layer.Image.Format);

        var pixels = new byte[layer.Image.PixelWidth * layer.Image.PixelHeight * 4];
        layer.Image.CopyPixels(pixels, layer.Image.PixelWidth * 4, 0);
        var inked = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] > 0) inked++;
        }
        Assert.True(inked > 100, $"Expected inked curve pixels, got {inked}");
    }

    [Fact]
    public void Rasterizer_LargeViewportUsesNativeDensity()
    {
        Assert.Equal(1.5, ChartRasterizer.ChooseDensity(1600, 600, 1.5), 6);
        Assert.Equal(3.0, ChartRasterizer.ChooseDensity(600, 200, 1.5), 6);
    }

    [Fact]
    public void Rasterizer_HonoursCancellation()
    {
        var run = new ChartSamplePoint[] { new(0, 30), new(2000, 60) };
        var req = new ChartRasterizer.RasterRequest(
            0,
            [new ChartSeriesSnapshot { ColorSlot = 0, ScaleGroup = 0, Runs = [run], Min = 0, Max = 100, Visible = true }],
            0, 60_000, 2000, 0, 100, 200, 50, 1.0, 1.5, Colors.Cyan, Colors.Transparent, 1, 1);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Null(ChartRasterizer.Rasterize(req, cts.Token));
    }

    // --- STA control smoke tests ----------------------------------------------------------------

    [Fact]
    public void SmoothTimePlot_AndSparklineControl_RenderAndEvaluateHoverOnSta()
    {
        Exception? failure = null;
        ChartHoverEvaluation hover = default;
        var hasHover = false;

        var thread = new Thread(() =>
        {
            var prevForceOff = ChartMotionSettings.ForceOff;
            ChartMotionSettings.ForceOff = true;
            try
            {
                var plot = new SmoothTimePlot
                {
                    Width = 300,
                    Height = 80,
                    PrimaryBrush = new SolidColorBrush(Colors.DeepSkyBlue),
                    SecondaryBrush = new SolidColorBrush(Colors.Orange),
                    ReferenceBrush = new SolidColorBrush(Colors.Gray),
                    StrokeThickness = 1.5
                };

                plot.Measure(new Size(300, 80));
                plot.Arrange(new Rect(0, 0, 300, 80));

                var run = new ChartSamplePoint[]
                {
                    new(0, 40),
                    new(2000, 50),
                    new(4000, 60),
                    new(6000, 70)
                };

                plot.Data = new ChartPlotSnapshot
                {
                    ContentKey = 1,
                    LatestSampleMs = 6000,
                    OldestSampleMs = 0,
                    WindowEndMs = 6000,
                    SpanMs = 6000,
                    IntervalMs = 2000,
                    ReferenceValue = 55,
                    ReferenceScaleGroup = 0,
                    Series =
                    [
                        new ChartSeriesSnapshot
                        {
                            ColorSlot = 0, ScaleGroup = 0, Runs = [run],
                            Min = 20, Max = 100, FillOpacity = 0.2, Visible = true, ContentKey = 10, GeometryHash = 1
                        }
                    ]
                };

                hasHover = plot.TryEvaluateHover(150.0, forceTextRefresh: true, out hover);

                var spark = new SparklineControl
                {
                    Width = 200,
                    Height = 18,
                    Points = [40, 45, 62, 58, 70],
                    Minimum = 30,
                    Maximum = 80,
                    Stroke = new SolidColorBrush(Colors.DeepSkyBlue),
                    Fill = new SolidColorBrush(Color.FromArgb(40, 0, 191, 255))
                };
                spark.Measure(new Size(200, 18));
                spark.Arrange(new Rect(0, 0, 200, 18));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                ChartMotionSettings.ForceOff = prevForceOff;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(hasHover);
        Assert.True(hover.Primary.HasValue);
        Assert.Equal(55.0, hover.Primary.Value, precision: 1);
    }

    // --- Settings & XAML wiring tests -----------------------------------------------------------

    private static XDocument LoadEmbeddedXaml(string resource)
    {
        using var stream = typeof(SmoothChartTests).Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    [Theory]
    [InlineData("smooth", ChartMotionMode.Smooth)]
    [InlineData("fluid", ChartMotionMode.Smooth)]
    [InlineData("Balanced", ChartMotionMode.Balanced)]
    [InlineData("powersaving", ChartMotionMode.PowerSaving)]
    [InlineData("power-saving", ChartMotionMode.PowerSaving)]
    [InlineData("pixel", ChartMotionMode.PowerSaving)]
    [InlineData("off", ChartMotionMode.Off)]
    [InlineData("unknown-value", ChartMotionMode.Balanced)]
    [InlineData(null, ChartMotionMode.Balanced)]
    public void MotionSettings_ParseCoversAllModesAndFallback(string? raw, ChartMotionMode expected)
    {
        Assert.Equal(expected, ChartMotionSettings.Parse(raw));
    }

    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml", "ChartAnimationBox")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml", "ThemeChartAnimBox")]
    public void ChartAnimationsSelectorAppearsExactlyOnce(string resource, string expectedName)
    {
        var doc = LoadEmbeddedXaml(resource);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "TextBlock" &&
            ((string?)e.Attribute("Text") ?? "").Contains("S0674"));

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "ComboBox" &&
            (string?)e.Attribute(xaml + "Name") == expectedName);
    }

    [Fact]
    public void ChartSpansUse1mAndRemove2mBindings()
    {
        var compact = LoadEmbeddedXaml("Nitrous.Tests.NitrousDashboard.xaml");
        var silicon = LoadEmbeddedXaml("Nitrous.Tests.DesktopSiliconPage.xaml");

        string AllAttrs(XDocument doc) => string.Join("\n", doc.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value));
        var compactAttrs = AllAttrs(compact);
        var siliconAttrs = AllAttrs(silicon);

        Assert.Contains("Binding ChartSpan1", compactAttrs);
        Assert.Contains("Binding CpuChartSpan1", compactAttrs);
        Assert.Contains("Binding GpuChartSpan1", compactAttrs);
        Assert.DoesNotContain("ChartSpan2", compactAttrs);

        Assert.Contains("Binding CpuChartSpan1", siliconAttrs);
        Assert.Contains("Binding GpuChartSpan1", siliconAttrs);
        Assert.DoesNotContain("ChartSpan2", siliconAttrs);
    }

    [Fact]
    public void SpanAndAnimationLocalizationKeysResolve()
    {
        Assert.Equal("1m", Loc.X("S0015"));
        Assert.Equal("Show the last 1 minute.", Loc.X("S0016"));
        Assert.Equal("Chart animations", Loc.X("S0674"));
        var tip = Loc.X("S0675");
        Assert.False(string.IsNullOrWhiteSpace(tip));
        Assert.NotEqual("S0675", tip);
    }
}
