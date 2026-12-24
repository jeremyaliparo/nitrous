using System;
using System.Collections.Generic;

namespace Nitrous.Ui.Charts;

/// <summary>One cubic Bézier segment (start, control1, control2, end) in pixel coordinates.</summary>
public readonly record struct ChartCubic(
    double X0, double Y0,
    double X1, double Y1,
    double X2, double Y2,
    double X3, double Y3)
{
    public (double X, double Y) Evaluate(double t)
    {
        var u = 1.0 - t;
        var a = u * u * u;
        var b = 3.0 * u * u * t;
        var c = 3.0 * u * t * t;
        var d = t * t * t;
        return (
            a * X0 + b * X1 + c * X2 + d * X3,
            a * Y0 + b * Y1 + c * Y2 + d * Y3);
    }

    /// <summary>De Casteljau subdivision at <paramref name="t"/>.</summary>
    public (ChartCubic Left, ChartCubic Right) Split(double t)
    {
        var ax = X0 + (X1 - X0) * t;
        var ay = Y0 + (Y1 - Y0) * t;
        var bx = X1 + (X2 - X1) * t;
        var by = Y1 + (Y2 - Y1) * t;
        var cx = X2 + (X3 - X2) * t;
        var cy = Y2 + (Y3 - Y2) * t;

        var dx = ax + (bx - ax) * t;
        var dy = ay + (by - ay) * t;
        var ex = bx + (cx - bx) * t;
        var ey = by + (cy - by) * t;

        var fx = dx + (ex - dx) * t;
        var fy = dy + (ey - dy) * t;

        return (
            new ChartCubic(X0, Y0, ax, ay, dx, dy, fx, fy),
            new ChartCubic(fx, fy, ex, ey, cx, cy, X3, Y3));
    }

    /// <summary>Sub-curve on <c>[t0, t1]</c>, preserving exact shape.</summary>
    public ChartCubic Part(double t0, double t1)
    {
        var head = t1 < 1.0 ? Split(t1).Left : this;
        if (t0 <= 0.0 || t1 <= 0.0)
            return head;
        return head.Split(Math.Min(1.0, t0 / t1)).Right;
    }

    public ChartCubic ClampY(double minY, double maxY) => new(
        X0, Math.Clamp(Y0, minY, maxY),
        X1, Math.Clamp(Y1, minY, maxY),
        X2, Math.Clamp(Y2, minY, maxY),
        X3, Math.Clamp(Y3, minY, maxY));
}

/// <summary>
/// Port of Argus's monotone cubic Hermite spline math (<c>charts.rs</c> / <c>geometry.rs</c>).
/// Uses Brodlie's weighted harmonic mean tangents for unevenly spaced timestamps, guaranteeing
/// strict monotonicity (zero overshoot on spikes or flat segments) and identical evaluation
/// between rasterization and hover readouts.
/// </summary>
public static class ChartCurveMath
{
    private const double Epsilon = 1e-12;

    /// <summary>
    /// Splits ordered samples into contiguous runs, breaking at invalid readings or gaps longer
    /// than <paramref name="maxGapMs"/>.
    /// </summary>
    public static ChartSamplePoint[][] SplitRuns<T>(
        IReadOnlyList<T> samples,
        Func<T, double> timeSelector,
        Func<T, double?> valueSelector,
        double maxGapMs)
    {
        if (samples.Count == 0)
            return Array.Empty<ChartSamplePoint[]>();

        var runs = new List<ChartSamplePoint[]>(2);
        var current = new List<ChartSamplePoint>(Math.Min(samples.Count, 128));
        var previousTime = double.NaN;

        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            var value = valueSelector(sample);
            if (value is not { } v || !double.IsFinite(v))
            {
                if (current.Count > 0)
                {
                    runs.Add(current.ToArray());
                    current.Clear();
                }
                previousTime = double.NaN;
                continue;
            }

            var time = timeSelector(sample);
            if (!double.IsFinite(time))
                continue;

            if (current.Count > 0 && time - previousTime > maxGapMs)
            {
                runs.Add(current.ToArray());
                current.Clear();
            }

            // Guard against non-monotonic duplicate timestamps which would cause zero-span divisions.
            if (current.Count > 0 && time <= previousTime)
            {
                current[^1] = new ChartSamplePoint(previousTime, v);
                continue;
            }

            current.Add(new ChartSamplePoint(time, v));
            previousTime = time;
        }

        if (current.Count > 0)
            runs.Add(current.ToArray());

        return runs.Count == 0 ? Array.Empty<ChartSamplePoint[]>() : runs.ToArray();
    }

    /// <summary>
    /// Weighted harmonic mean tangent between two adjacent secant slopes (Argus <c>Slope::tangent</c>).
    /// Zero whenever the slopes disagree in sign or either is flat, preventing overshoot.
    /// </summary>
    public static double HarmonicTangent(double leftSpan, double leftSlope, double rightSpan, double rightSlope)
    {
        if (leftSlope * rightSlope <= 0.0)
            return 0.0;

        var wLeft = (2.0 * rightSpan) + leftSpan;
        var wRight = rightSpan + (2.0 * leftSpan);
        return (wLeft + wRight) / ((wLeft / leftSlope) + (wRight / rightSlope));
    }

    /// <summary>
    /// Computes per-point Hermite tangents <c>dy/dt</c> for a run of samples in <c>O(N)</c> with
    /// zero allocations.
    /// </summary>
    public static void ComputeTangents(ReadOnlySpan<ChartSamplePoint> run, Span<double> tangents)
    {
        var n = run.Length;
        if (n == 0)
            return;

        if (n == 1)
        {
            tangents[0] = 0.0;
            return;
        }

        var prevSpan = Math.Max(run[1].TimeMs - run[0].TimeMs, Epsilon);
        var prevSlope = (run[1].Value - run[0].Value) / prevSpan;
        tangents[0] = prevSlope;

        for (var i = 1; i < n - 1; i++)
        {
            var nextSpan = Math.Max(run[i + 1].TimeMs - run[i].TimeMs, Epsilon);
            var nextSlope = (run[i + 1].Value - run[i].Value) / nextSpan;
            tangents[i] = HarmonicTangent(prevSpan, prevSlope, nextSpan, nextSlope);
            prevSpan = nextSpan;
            prevSlope = nextSlope;
        }

        tangents[n - 1] = prevSlope;
    }

    /// <summary>
    /// Evaluates the exact monotone cubic height at <paramref name="timeMs"/> across a run, using
    /// only the 4 neighboring samples around <paramref name="timeMs"/> (Argus <c>curve_at</c>).
    /// Returns <c>double.NaN</c> when outside the run.
    /// </summary>
    public static double EvaluateAt(ReadOnlySpan<ChartSamplePoint> run, double timeMs)
    {
        var n = run.Length;
        if (n == 0 || timeMs < run[0].TimeMs || timeMs > run[n - 1].TimeMs)
            return double.NaN;

        if (n == 1)
            return timeMs == run[0].TimeMs ? run[0].Value : double.NaN;

        // Partition point: first index with TimeMs >= timeMs.
        var lo = 0;
        var hi = n;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (run[mid].TimeMs < timeMs) lo = mid + 1;
            else hi = mid;
        }

        var right = lo;
        if (right == 0)
            return run[0].TimeMs == timeMs ? run[0].Value : double.NaN;
        if (right >= n)
            return double.NaN;

        var before = run[right - 1];
        var after = run[right];

        var midSpan = Math.Max(after.TimeMs - before.TimeMs, Epsilon);
        var midSlope = (after.Value - before.Value) / midSpan;

        var leftTangent = right >= 2
            ? HarmonicTangent(
                Math.Max(before.TimeMs - run[right - 2].TimeMs, Epsilon),
                (before.Value - run[right - 2].Value) / Math.Max(before.TimeMs - run[right - 2].TimeMs, Epsilon),
                midSpan,
                midSlope)
            : midSlope;

        var rightTangent = right + 1 < n
            ? HarmonicTangent(
                midSpan,
                midSlope,
                Math.Max(run[right + 1].TimeMs - after.TimeMs, Epsilon),
                (run[right + 1].Value - after.Value) / Math.Max(run[right + 1].TimeMs - after.TimeMs, Epsilon))
            : midSlope;

        var t = Math.Clamp((timeMs - before.TimeMs) / midSpan, 0.0, 1.0);
        var t2 = t * t;
        var t3 = t2 * t;

        return ((2.0 * t3) - (3.0 * t2) + 1.0) * before.Value
             + ((t3 - (2.0 * t2) + t) * midSpan * leftTangent)
             + ((-2.0 * t3) + (3.0 * t2)) * after.Value
             + ((t3 - t2) * midSpan * rightTangent);
    }

    /// <summary>
    /// Evaluates the exact monotone cubic height across gap-split runs; returns <c>double.NaN</c>
    /// inside gaps or outside recorded history.
    /// </summary>
    public static double EvaluateAtRuns(ChartSamplePoint[][] runs, double timeMs)
    {
        if (runs.Length == 0)
            return double.NaN;

        // Runs are chronologically ordered and non-overlapping; binary search by run end time.
        var lo = 0;
        var hi = runs.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var run = runs[mid];
            if (run.Length == 0)
            {
                lo = mid + 1;
                continue;
            }

            if (timeMs < run[0].TimeMs)
                hi = mid - 1;
            else if (timeMs > run[^1].TimeMs)
                lo = mid + 1;
            else
                return EvaluateAt(run, timeMs);
        }

        return double.NaN;
    }

    /// <summary>
    /// Finds the index range of samples touching <c>[startMs, endMs]</c>, including both ends of
    /// crossing segments (Argus <c>visible_samples</c>).
    /// </summary>
    public static (int Start, int EndExclusive) VisibleRange(ReadOnlySpan<ChartSamplePoint> run, double startMs, double endMs)
    {
        var n = run.Length;
        if (n == 0)
            return (0, 0);

        // First index >= startMs, then step back 1 so the crossing segment is included.
        var lo = 0;
        var hi = n;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (run[mid].TimeMs < startMs) lo = mid + 1;
            else hi = mid;
        }
        var first = Math.Max(0, lo - 1);

        // First index > endMs, then include 1 more so the right crossing segment is included.
        lo = first;
        hi = n;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (run[mid].TimeMs <= endMs) lo = mid + 1;
            else hi = mid;
        }
        var last = Math.Min(n, lo + 1);
        return (first, last);
    }

    /// <summary>
    /// Builds pixel-space monotone cubic Bézier segments for a run clipped to
    /// <c>[clipStartMs, clipEndMs]</c>, preserving exact boundary tangents via 1-sample neighbours
    /// and de Casteljau splitting (Argus <c>clipped_run</c>).
    /// </summary>
    public static void BuildClippedCubics(
        ReadOnlySpan<ChartSamplePoint> run,
        double clipStartMs,
        double clipEndMs,
        double geometryStartMs,
        double spanMs,
        double plotWidth,
        double leftDip,
        double minValue,
        double maxValue,
        double plotHeight,
        double strokeWidth,
        List<ChartCubic> output)
    {
        var (visStart, visEnd) = VisibleRange(run, clipStartMs, clipEndMs);
        var visLen = visEnd - visStart;
        if (visLen < 2)
            return;

        // Include one extra sample on each side so the tangents at the clipped ends match the full run.
        var nbrStart = Math.Max(0, visStart - 1);
        var nbrEnd = Math.Min(run.Length, visEnd + 1);
        var nbrSlice = run[nbrStart..nbrEnd];
        var nbrCount = nbrSlice.Length;

        var valueSpan = Math.Max(maxValue - minValue, Epsilon);
        var usableHeight = Math.Max(1.0, plotHeight - (strokeWidth * 0.5));
        var topInset = strokeWidth * 0.5;

        double ToX(double atMs) => ((atMs - geometryStartMs) / spanMs * plotWidth) - leftDip;
        double ToY(double v) => plotHeight - (((v - minValue) / valueSpan) * usableHeight);

        Span<double> tangents = nbrCount <= 512
            ? stackalloc double[nbrCount]
            : new double[nbrCount];
        ComputeTangents(nbrSlice, tangents);

        var segFirst = visStart - nbrStart;
        var segCount = visLen - 1;
        var yMinClamp = -(strokeWidth + 2.0);
        var yMaxClamp = plotHeight + strokeWidth + 2.0;

        for (var k = 0; k < segCount; k++)
        {
            var i = segFirst + k;
            var a = nbrSlice[i];
            var b = nbrSlice[i + 1];

            var fromMs = Math.Max(a.TimeMs, clipStartMs);
            var toMs = Math.Min(b.TimeMs, clipEndMs);
            if (toMs < fromMs || (fromMs == toMs && b.TimeMs != a.TimeMs))
                continue;

            var x0 = ToX(a.TimeMs);
            var x3 = ToX(b.TimeMs);
            var y0 = ToY(a.Value);
            var y3 = ToY(b.Value);

            var dt = Math.Max(b.TimeMs - a.TimeMs, Epsilon);
            var dxThird = (x3 - x0) / 3.0;
            // Note: pixel Y increases downward, so dY/dt = -(usableHeight / valueSpan) * dv/dt.
            var yScale = -(usableHeight / valueSpan);
            var c1y = y0 + (tangents[i] * yScale * (dt / 3.0));
            var c2y = y3 - (tangents[i + 1] * yScale * (dt / 3.0));

            var cubic = new ChartCubic(
                x0, y0,
                x0 + dxThird, c1y,
                x3 - dxThird, c2y,
                x3, y3);

            if (fromMs != a.TimeMs || toMs != b.TimeMs)
            {
                var t0 = Math.Clamp((fromMs - a.TimeMs) / dt, 0.0, 1.0);
                var t1 = Math.Clamp((toMs - a.TimeMs) / dt, 0.0, 1.0);
                cubic = cubic.Part(t0, t1);

                // Direct time projection preserves precision when a predecessor is distant.
                var leftX = ToX(fromMs);
                var rightX = ToX(toMs);
                cubic = new ChartCubic(
                    leftX, cubic.Y0,
                    leftX + ((rightX - leftX) / 3.0), cubic.Y1,
                    leftX + ((rightX - leftX) * (2.0 / 3.0)), cubic.Y2,
                    rightX, cubic.Y3);
            }

            if (!double.IsFinite(cubic.X0) || !double.IsFinite(cubic.Y0) ||
                !double.IsFinite(cubic.X3) || !double.IsFinite(cubic.Y3))
                continue;

            // Keep Y finite within plot + stroke margin so off-scale peaks don't blow out raster bounds.
            cubic = cubic.ClampY(Math.Min(yMinClamp, -topInset), yMaxClamp);
            output.Add(cubic);
        }
    }

    /// <summary>
    /// Computes monotone cubic tangents for evenly spaced values (used by <c>SparklineControl</c>,
    /// matching Argus <c>curve-math.ts:tangents</c>).
    /// </summary>
    public static void ComputeUniformTangents(ReadOnlySpan<double> ys, Span<double> tangents)
    {
        var n = ys.Length;
        if (n == 0) return;
        if (n == 1) { tangents[0] = 0.0; return; }

        tangents[0] = ys[1] - ys[0];
        for (var i = 1; i < n - 1; i++)
        {
            var d0 = ys[i] - ys[i - 1];
            var d1 = ys[i + 1] - ys[i];
            tangents[i] = d0 * d1 <= 0.0 ? 0.0 : (d0 + d1) * 0.5;
        }
        tangents[n - 1] = ys[n - 1] - ys[n - 2];

        // Fritsch–Carlson monotonicity clamp (a^2 + b^2 <= 9).
        for (var i = 0; i < n - 1; i++)
        {
            var d = ys[i + 1] - ys[i];
            if (Math.Abs(d) < Epsilon)
            {
                tangents[i] = 0.0;
                tangents[i + 1] = 0.0;
                continue;
            }

            var a = tangents[i] / d;
            var b = tangents[i + 1] / d;
            var s = (a * a) + (b * b);
            if (s > 9.0)
            {
                var tau = 3.0 / Math.Sqrt(s);
                tangents[i] = tau * a * d;
                tangents[i + 1] = tau * b * d;
            }
        }
    }
}
