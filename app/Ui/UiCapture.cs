using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nitrous.Diagnostics;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Application = System.Windows.Application;

namespace Nitrous.Ui;

/// <summary>
/// Renders a dashboard page to a PNG offscreen, so a screenshot does not depend on the window being
/// visible, on top, or on the screen not being locked.
///
/// This exists because capturing the desktop is the wrong tool for the job: it picks up whatever is
/// behind the rounded transparent corners, it cannot produce a 2x asset, it fights the foreground
/// lock, and on a scaled display it silently returns the wrong pixel size. Rendering the visual tree
/// avoids all of that and needs no elevation.
///
/// The window is still shown, at an off-screen position, because the view model only starts polling
/// once the window is visible and the GPU page only polls while it is the active page.
/// </summary>
internal static class UiCapture
{
    public static int Run(string page, string outputPath, double scale, int settleMs)
    {
        try
        {
            if (page.StartsWith("overlay", StringComparison.OrdinalIgnoreCase))
                return SaveOverlayShowcase(outputPath, scale);

            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            Nitrous.Ui.Charts.ChartMotionSettings.ForceOff = true;
            Nitrous.Ui.UiTransitionSettings.ForceOff = true;
            Nitrous.Ui.IconMotionSettings.ForceOff = true;
            Nitrous.Ui.WindowTransitionSettings.ForceOff = true;

            SettingsProfile.Use(page.StartsWith("desktop", StringComparison.OrdinalIgnoreCase) ? "Desktop" : string.Empty);

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ThemeManager.Initialise(app);

            NitrousDashboard? window = null;
            FanCurveWindow? curve = null;
            Window target;

            if (page.StartsWith("desktop", StringComparison.OrdinalIgnoreCase))
            {
                var desktop = new Nitrous.Ui.Desktop.DesktopDashboard
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000,
                    ShowActivated = false,
                    Topmost = false
                };

                desktop.Show();
                desktop.ShowPageForCapture(page);
                target = desktop;
            }
            else if (page.StartsWith("swatches", StringComparison.OrdinalIgnoreCase))
            {
                var swatches = new SwatchWindow
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000,
                    ShowActivated = false,
                    Topmost = false
                };

                swatches.Show();
                target = swatches;
            }
            else
            {
                window = new NitrousDashboard
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000,
                    ShowActivated = false,
                    Topmost = false
                };

                window.Show();
                window.SelectPageForCapture(page);
                target = window;

                // The fan-curve editor is a separate window; render it when asked, after the
                // dashboard has supplied its view model.
                if (page.StartsWith("curve", StringComparison.OrdinalIgnoreCase))
                {
                    curve = new FanCurveWindow((DashboardViewModel)window.DataContext)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -32000,
                        Top = -32000,
                        ShowActivated = false,
                        Topmost = false
                    };
                    curve.Show();
                    target = curve;
                }
            }

            var wait = settleMs > 0 ? settleMs : DefaultSettleFor(page);
            Logger.Info($"Capture: page '{page}' at scale {scale}, settling {wait} ms, writing '{outputPath}'.");

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wait) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    // A capture has no mouse: place the temperature readout on the newest tenth so the
                    // shot shows the hover state, right before the frame is rendered.
                    if (page.Contains("chart-hover", StringComparison.OrdinalIgnoreCase))
                        window?.ShowTemperatureHoverForCapture(0.9);
                    if (page.Contains("gpu-hover", StringComparison.OrdinalIgnoreCase))
                        window?.ShowGpuPowerHoverForCapture(0.95);
                    if (page.Contains("gpu-asleep", StringComparison.OrdinalIgnoreCase))
                        window?.ShowGpuAsleepForCapture();
                    if (page.Contains("gpu-mux-preview", StringComparison.OrdinalIgnoreCase))
                        window?.ShowGpuMuxPreviewForCapture(dds: false);
                    if (page.Contains("gpu-dds-preview", StringComparison.OrdinalIgnoreCase))
                        window?.ShowGpuMuxPreviewForCapture(dds: true);

                    Save(target, outputPath, scale);
                }
                catch (Exception ex)
                {
                    Logger.Error("Capture: failed to render the page.", ex);
                    Environment.ExitCode = 2;
                }

                curve?.Close();
                app.Shutdown();
            };
            timer.Start();

            app.Run();
            return Environment.ExitCode;
        }
        catch (Exception ex)
        {
            Logger.Error("Capture: failed to start.", ex);
            return 1;
        }
    }

    /// <summary>
    /// The GPU page polls NVML on a 2 s tick and re-reads the PnP state first, so a short wait
    /// captures placeholder zeros and a generic "NVIDIA GPU" header. The others only need a
    /// telemetry tick.
    /// </summary>
    private static int DefaultSettleFor(string page)
    {
        var key = page.ToLowerInvariant();
        if (key.StartsWith("swatches", StringComparison.Ordinal)) return 600;
        if (key.StartsWith("gpu", StringComparison.Ordinal)) return 10000;
        if (key.StartsWith("lighting", StringComparison.Ordinal) || key is "kb" or "keyboard") return 4000;
        return 3500;
    }

    private static void Save(Window window, string path, double scale)
    {
        scale = Math.Clamp(scale, 1, 4);
        window.UpdateLayout();

        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;

        if (double.IsNaN(width) || double.IsNaN(height) || width <= 0 || height <= 0)
            throw new InvalidOperationException("the window has no measured size yet");

        var bitmap = new RenderTargetBitmap(
            (int)Math.Round(width * scale),
            (int)Math.Round(height * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);

        bitmap.Render(window);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = File.Create(path);
        encoder.Save(stream);

        Logger.Info($"Capture: wrote {path} ({(int)Math.Round(width * scale)}x{(int)Math.Round(height * scale)}).");
    }

    private static int SaveOverlayShowcase(string path, double scale)
    {
        var s = (float)Math.Clamp(scale, 1.0, 4.0);
        var metrics = MonitorMetric.CpuTemp | MonitorMetric.CpuLoad | MonitorMetric.CpuClock |
                      MonitorMetric.GpuTemp | MonitorMetric.GpuLoad | MonitorMetric.GpuPower |
                      MonitorMetric.Ram | MonitorMetric.Battery | MonitorMetric.PowerMode;
        var compactMetrics = MonitorMetric.CpuTemp | MonitorMetric.CpuLoad |
                             MonitorMetric.GpuTemp | MonitorMetric.GpuLoad | MonitorMetric.Ram;

        var items = new List<(string Label, Bitmap Shot, bool OnLight)>
        {
            ("NITRO · HORIZONTAL · DARK",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Nitro, OverlayLayout.Horizontal,
                    OverlayThemeMode.Dark, MonitorOverlayPreferences.FontAuto, 100, 85, compactMetrics, true, s), false),
            ("CARD · HORIZONTAL · DARK",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Card, OverlayLayout.Horizontal,
                    OverlayThemeMode.Dark, MonitorOverlayPreferences.FontAuto, 100, 85, compactMetrics, true, s), false),
            ("PILL · HORIZONTAL · DARK",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Pill, OverlayLayout.Horizontal,
                    OverlayThemeMode.Dark, MonitorOverlayPreferences.FontAuto, 100, 85, compactMetrics, true, s), false),
            ("MINIMAL · HORIZONTAL · DARK",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Minimal, OverlayLayout.Horizontal,
                    OverlayThemeMode.Dark, MonitorOverlayPreferences.FontAuto, 100, 85, compactMetrics, true, s), false),
            ("METERS · HORIZONTAL · DARK (CASCADIA MONO)",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Meters, OverlayLayout.Horizontal,
                    OverlayThemeMode.Dark, "Cascadia Mono", 100, 90, compactMetrics, true, s), false),
            ("NITRO · VERTICAL · DARK",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Nitro, OverlayLayout.Vertical,
                    OverlayThemeMode.Dark, MonitorOverlayPreferences.FontAuto, 100, 88, metrics, true, s), false),
            ("METERS · VERTICAL · LIGHT (BAHNSCHRIFT)",
                HardwareOverlayForm.RenderPreview(OverlayDesign.Meters, OverlayLayout.Vertical,
                    OverlayThemeMode.Light, "Bahnschrift", 100, 92, metrics, true, s), true)
        };

        try
        {
            var pad = (int)Math.Round(20 * s);
            var gap = (int)Math.Round(16 * s);
            var labelH = (int)Math.Round(18 * s);

            using var captionFont = new Font("Segoe UI", 9.5f * s, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var measureBmp = new Bitmap(1, 1);
            using var measureG = Graphics.FromImage(measureBmp);

            var horizMaxW = 0;
            var horizTotalH = pad;
            for (var i = 0; i < 5; i++)
            {
                var capW = (int)Math.Ceiling(measureG.MeasureString(items[i].Label, captionFont).Width);
                horizMaxW = Math.Max(horizMaxW, Math.Max(items[i].Shot.Width, capW));
                horizTotalH += labelH + items[i].Shot.Height + gap;
            }

            var col1W = Math.Max(items[5].Shot.Width, (int)Math.Ceiling(measureG.MeasureString(items[5].Label, captionFont).Width));
            var col2W = Math.Max(items[6].Shot.Width, (int)Math.Ceiling(measureG.MeasureString(items[6].Label, captionFont).Width));
            var vertW = col1W + gap * 2 + col2W;
            var vertH = Math.Max(items[5].Shot.Height, items[6].Shot.Height) + labelH + pad;

            var canvasW = Math.Max(horizMaxW, vertW) + pad * 2;
            var canvasH = horizTotalH + vertH + pad;

            using var canvas = new Bitmap(canvasW, canvasH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                using var bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new Rectangle(0, 0, canvasW, canvasH),
                    System.Drawing.Color.FromArgb(255, 24, 28, 38),
                    System.Drawing.Color.FromArgb(255, 14, 16, 22),
                    135f);
                g.FillRectangle(bg, 0, 0, canvasW, canvasH);

                using var captionBrush = new SolidBrush(System.Drawing.Color.FromArgb(200, 190, 200, 220));

                var y = pad;
                for (var i = 0; i < 5; i++)
                {
                    g.DrawString(items[i].Label, captionFont, captionBrush, pad, y);
                    y += labelH;
                    g.DrawImageUnscaled(items[i].Shot, pad, y);
                    y += items[i].Shot.Height + gap;
                }

                var vx = pad;
                for (var i = 5; i < items.Count; i++)
                {
                    g.DrawString(items[i].Label, captionFont, captionBrush, vx, y);
                    var shotY = y + labelH;
                    if (items[i].OnLight)
                    {
                        using var lightBackdrop = new SolidBrush(System.Drawing.Color.FromArgb(255, 224, 230, 238));
                        var bgPad = (int)Math.Round(10 * s);
                        g.FillRectangle(lightBackdrop, vx - bgPad / 2, shotY - bgPad / 2,
                            items[i].Shot.Width + bgPad, items[i].Shot.Height + bgPad);
                    }
                    g.DrawImageUnscaled(items[i].Shot, vx, shotY);
                    vx += (i == 5 ? col1W : col2W) + gap * 2;
                }
            }

            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            canvas.Save(path, ImageFormat.Png);
            Logger.Info($"Capture: wrote {path} ({canvasW}x{canvasH}).");
            return 0;
        }
        finally
        {
            foreach (var item in items)
                item.Shot.Dispose();
        }
    }
}
