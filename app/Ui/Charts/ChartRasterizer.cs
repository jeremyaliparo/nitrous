using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using DrawingColor = System.Drawing.Color;
using DrawingPen = System.Drawing.Pen;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using DrawingLinearGradientBrush = System.Drawing.Drawing2D.LinearGradientBrush;
using MediaColor = System.Windows.Media.Color;

namespace Nitrous.Ui.Charts;

/// <summary>One pre-rasterized, overscanned curve layer for a single Y-axis scale group.</summary>
public sealed class ChartRasterLayer
{
    public required int ScaleGroup { get; init; }
    public required BitmapSource Image { get; init; }
    public required double OffsetX { get; init; }
    public required double WidthDip { get; init; }
    public required double HeightDip { get; init; }
    public required double PlotWidth { get; init; }
    public required double PlotHeight { get; init; }
    public required double StrokeWidth { get; init; }
    public required double GeometryStartMs { get; init; }
    public required double SpanMs { get; init; }
    public required double DrawnMin { get; init; }
    public required double DrawnMax { get; init; }
    public required ulong ContentKey { get; init; }
    public required ulong RevisionKey { get; init; }
}

/// <summary>
/// 100% CPU-only overscanned curve rasterizer ported from Argus (<c>geometry.rs</c>,
/// <c>worker.rs</c>, <c>sprites.rs</c>).
///
/// Renders monotone cubic Bézier strokes and top-to-bottom faded area fills via GDI+
/// (<c>Format32bppPArgb</c>) directly into a pooled managed byte buffer, then freezes an
/// immutable WPF <see cref="BitmapSource"/> (<c>Pbgra32</c>) off the UI thread. Touches zero
/// Direct3D / DXGI / Vulkan / OpenGL / NVML APIs, so a sleeping dGPU in D3 is never woken.
/// </summary>
public static class ChartRasterizer
{
    /// <summary>Scroll overscan fraction on each side (Argus <c>OVERSCAN = 0.125</c>).</summary>
    public const double OverscanFraction = 0.125;

    /// <summary>Above 1M physical pixels, render at native device scale (Argus <c>LARGE_PLOT_PIXELS</c>).</summary>
    public const double LargePlotPixels = 1024.0 * 1024.0;

    public const int MaxDimension = 4096;
    public const int MaxPixelBytes = 16 << 20;

    /// <summary>Argus dash lengths in logical pixels: 4 px on, 3 px off.</summary>
    private const float DashOnPx = 4.0f;
    private const float DashOffPx = 3.0f;

    public readonly record struct RasterRequest(
        int ScaleGroup,
        IReadOnlyList<ChartSeriesSnapshot> Series,
        double GeometryStartMs,
        double SpanMs,
        double IntervalMs,
        double DrawnMin,
        double DrawnMax,
        double PlotWidth,
        double PlotHeight,
        double DpiScale,
        double StrokeWidth,
        MediaColor PrimaryColor,
        MediaColor SecondaryColor,
        ulong ContentKey,
        ulong RevisionKey);

    /// <summary>
    /// Chooses 2x supersampled density for normal charts and native device density for large
    /// viewports (Argus <c>geometry::plot_density</c>).
    /// </summary>
    public static double ChooseDensity(double plotWidth, double plotHeight, double dpiScale)
    {
        var safeDpi = Math.Clamp(double.IsFinite(dpiScale) ? dpiScale : 1.0, 1.0, 4.0);
        var devicePixels = plotWidth * plotHeight * safeDpi * safeDpi;
        return devicePixels >= LargePlotPixels ? safeDpi : safeDpi * 2.0;
    }

    /// <summary>Positive modulo 1 (Euclidean remainder).</summary>
    public static double Mod1(double value)
    {
        var r = value - Math.Floor(value);
        return r < 0.0 ? r + 1.0 : r;
    }

    /// <summary>
    /// Computes horizontal texture bounds with Argus's sub-texel phase lock so every timestamp
    /// lands on the exact same fractional texel column across consecutive revisions.
    /// </summary>
    public static bool TryComputeLayout(
        in RasterRequest req,
        out double clipStartMs,
        out double clipEndMs,
        out double leftDip,
        out int pixelWidth,
        out int pixelHeight,
        out double density)
    {
        clipStartMs = clipEndMs = leftDip = density = 0.0;
        pixelWidth = pixelHeight = 0;

        if (!double.IsFinite(req.PlotWidth) || !double.IsFinite(req.PlotHeight) ||
            req.PlotWidth <= 1.0 || req.PlotHeight <= 1.0 ||
            !double.IsFinite(req.SpanMs) || req.SpanMs <= 0.0 ||
            !double.IsFinite(req.DrawnMax - req.DrawnMin) || req.DrawnMax <= req.DrawnMin)
            return false;

        var overscanMs = Math.Max(req.SpanMs * OverscanFraction, (req.IntervalMs * 2.5) + 500.0);
        clipStartMs = req.GeometryStartMs - overscanMs;
        clipEndMs = req.GeometryStartMs + req.SpanMs + overscanMs;

        var firstX = double.PositiveInfinity;
        var lastX = double.NegativeInfinity;
        var hasDrawable = false;

        foreach (var series in req.Series)
        {
            if (!series.Visible) continue;
            foreach (var run in series.Runs)
            {
                var (start, end) = ChartCurveMath.VisibleRange(run, clipStartMs, clipEndMs);
                if (end - start < 2) continue;
                hasDrawable = true;

                var t0 = Math.Clamp(run[start].TimeMs, clipStartMs, clipEndMs);
                var t1 = Math.Clamp(run[end - 1].TimeMs, clipStartMs, clipEndMs);
                var x0 = ((t0 - req.GeometryStartMs) / req.SpanMs) * req.PlotWidth;
                var x1 = ((t1 - req.GeometryStartMs) / req.SpanMs) * req.PlotWidth;
                if (x0 < firstX) firstX = x0;
                if (x1 > lastX) lastX = x1;
            }
        }

        if (!hasDrawable || !double.IsFinite(firstX) || !double.IsFinite(lastX) || lastX <= firstX)
            return false;

        var pad = Math.Max(2.0, req.StrokeWidth + 1.0);
        density = ChooseDensity(req.PlotWidth, req.PlotHeight, req.DpiScale);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            // Sub-texel phase lock (Argus geometry.rs:extent):
            // Ensures u(t) = ((t - geometryStart) / span * width - leftDip) * density
            // has the exact same fractional part for timestamp t across revisions.
            var phase = Mod1((req.GeometryStartMs / req.SpanMs) * req.PlotWidth * density);
            leftDip = (Math.Floor(((firstX - pad) * density) + phase) - phase) / density;

            var w = (int)Math.Ceiling((lastX + pad - leftDip) * density);
            var h = (int)Math.Ceiling(req.PlotHeight * density);
            if (w <= 0 || h <= 0)
                return false;

            var bytes = (long)w * h * 4L;
            if (w <= MaxDimension && h <= MaxDimension && bytes <= MaxPixelBytes)
            {
                pixelWidth = w;
                pixelHeight = h;
                return true;
            }

            density *= 0.5;
            if (density < 0.25)
                return false;
        }

        return false;
    }

    /// <summary>
    /// Rasterizes one scale-group layer on the CPU and returns a frozen WPF <see cref="BitmapSource"/>.
    /// Safe to invoke on any background threadpool thread.
    /// </summary>
    public static ChartRasterLayer? Rasterize(in RasterRequest req, CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return null;

        if (!TryComputeLayout(
                req,
                out var clipStartMs,
                out var clipEndMs,
                out var leftDip,
                out var pixelWidth,
                out var pixelHeight,
                out var density))
            return null;

        var stride = pixelWidth * 4;
        var byteCount = stride * pixelHeight;
        var buffer = ArrayPool<byte>.Shared.Rent(byteCount);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);

        try
        {
            Array.Clear(buffer, 0, byteCount);

            if (token.IsCancellationRequested)
                return null;

            using (var bitmap = new Bitmap(
                pixelWidth,
                pixelHeight,
                stride,
                DrawingPixelFormat.Format32bppPArgb,
                handle.AddrOfPinnedObject()))
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.CompositingMode = CompositingMode.SourceOver;
                g.ScaleTransform((float)density, (float)density);

                var cubics = new List<ChartCubic>(128);
                var strokeWidth = (float)Math.Max(0.75, req.StrokeWidth);
                var heightF = (float)req.PlotHeight;

                foreach (var series in req.Series)
                {
                    if (token.IsCancellationRequested)
                        return null;

                    if (!series.Visible)
                        continue;

                    var mediaColor = series.ColorSlot == 1 ? req.SecondaryColor : req.PrimaryColor;
                    if (mediaColor.A == 0)
                        continue;

                    foreach (var run in series.Runs)
                    {
                        cubics.Clear();
                        ChartCurveMath.BuildClippedCubics(
                            run,
                            clipStartMs,
                            clipEndMs,
                            req.GeometryStartMs,
                            req.SpanMs,
                            req.PlotWidth,
                            leftDip,
                            req.DrawnMin,
                            req.DrawnMax,
                            req.PlotHeight,
                            strokeWidth,
                            cubics);

                        if (cubics.Count == 0)
                            continue;

                        // Area fill: smooth top-to-bottom alpha fade matching Argus's chart fill mask.
                        if (series.FillOpacity > 0.001)
                        {
                            using var areaPath = BuildAreaPath(cubics, heightF);
                            var topAlpha = (int)Math.Clamp(
                                Math.Round(mediaColor.A * series.FillOpacity), 0, 255);
                            if (topAlpha > 0)
                            {
                                var topColor = DrawingColor.FromArgb(topAlpha, mediaColor.R, mediaColor.G, mediaColor.B);
                                var botColor = DrawingColor.FromArgb(0, mediaColor.R, mediaColor.G, mediaColor.B);
                                using var fillBrush = new DrawingLinearGradientBrush(
                                    new PointF(0f, 0f),
                                    new PointF(0f, Math.Max(1f, heightF)),
                                    topColor,
                                    botColor);
                                g.FillPath(fillBrush, areaPath);
                            }
                        }

                        // Curve stroke: monotone cubic Bézier path with rounded joins and caps.
                        using var linePath = BuildLinePath(cubics);
                        var strokeColor = DrawingColor.FromArgb(
                            mediaColor.A, mediaColor.R, mediaColor.G, mediaColor.B);
                        using var pen = new DrawingPen(strokeColor, strokeWidth)
                        {
                            LineJoin = LineJoin.Round,
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round
                        };

                        if (series.Dashed)
                        {
                            pen.DashPattern =
                            [
                                Math.Max(1f, DashOnPx / strokeWidth),
                                Math.Max(1f, DashOffPx / strokeWidth)
                            ];
                            pen.DashCap = DashCap.Round;
                        }

                        g.DrawPath(pen, linePath);
                    }
                }
            }

            if (token.IsCancellationRequested)
                return null;

            // Format32bppPArgb (GDI+) and PixelFormats.Pbgra32 (WPF) share identical BGRA
            // premultiplied memory layout on little-endian x64/ARM64 Windows.
            var dpi = 96.0 * density;
            var image = BitmapSource.Create(
                pixelWidth,
                pixelHeight,
                dpi,
                dpi,
                PixelFormats.Pbgra32,
                null,
                buffer,
                stride);
            image.Freeze();

            return new ChartRasterLayer
            {
                ScaleGroup = req.ScaleGroup,
                Image = image,
                OffsetX = leftDip,
                WidthDip = pixelWidth / density,
                HeightDip = pixelHeight / density,
                PlotWidth = req.PlotWidth,
                PlotHeight = req.PlotHeight,
                StrokeWidth = req.StrokeWidth,
                GeometryStartMs = req.GeometryStartMs,
                SpanMs = req.SpanMs,
                DrawnMin = req.DrawnMin,
                DrawnMax = req.DrawnMax,
                ContentKey = req.ContentKey,
                RevisionKey = req.RevisionKey
            };
        }
        finally
        {
            if (handle.IsAllocated)
                handle.Free();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static GraphicsPath BuildLinePath(List<ChartCubic> cubics)
    {
        var path = new GraphicsPath();
        for (var i = 0; i < cubics.Count; i++)
        {
            var c = cubics[i];
            path.AddBezier(
                (float)c.X0, (float)c.Y0,
                (float)c.X1, (float)c.Y1,
                (float)c.X2, (float)c.Y2,
                (float)c.X3, (float)c.Y3);
        }
        return path;
    }

    private static GraphicsPath BuildAreaPath(List<ChartCubic> cubics, float baselineY)
    {
        var path = new GraphicsPath();
        var first = cubics[0];
        var last = cubics[^1];

        path.AddLine((float)first.X0, baselineY, (float)first.X0, (float)first.Y0);
        for (var i = 0; i < cubics.Count; i++)
        {
            var c = cubics[i];
            path.AddBezier(
                (float)c.X0, (float)c.Y0,
                (float)c.X1, (float)c.Y1,
                (float)c.X2, (float)c.Y2,
                (float)c.X3, (float)c.Y3);
        }
        path.AddLine((float)last.X3, (float)last.Y3, (float)last.X3, baselineY);
        path.CloseFigure();
        return path;
    }
}
