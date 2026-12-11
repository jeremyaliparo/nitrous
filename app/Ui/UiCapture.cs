using System;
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
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            SettingsProfile.Use(page.StartsWith("desktop", StringComparison.OrdinalIgnoreCase) ? "Desktop" : string.Empty);
            WindowBackdrop.SuppressForCapture = true;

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
        finally
        {
            WindowBackdrop.SuppressForCapture = false;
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
        if (key.StartsWith("swatches")) return 600;
        if (key.StartsWith("gpu")) return 10000;
        if (key.StartsWith("lighting") || key is "kb" or "keyboard") return 4000;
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
}
