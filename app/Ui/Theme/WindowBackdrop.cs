using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Nitrous.Diagnostics;
using Nitrous.Managers;

using Brushes = System.Windows.Media.Brushes;

namespace Nitrous.Ui.Theme;

/// <summary>
/// Native Windows 11 DWM Acrylic backdrop (DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW).
/// Requires a non-layered window (AllowsTransparency = false) on Windows 11 22H2+ (build 22621+),
/// so WPF stays on the hardware Direct3D path while DWM composites the blur on the GPU.
/// </summary>
internal static partial class WindowBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindow = 3;

    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmwcpRoundSmall = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins pMarInset);

    /// <summary>Disabled during offscreen --screenshot capture so exported PNGs stay crisp and opaque.</summary>
    public static bool SuppressForCapture { get; set; }

    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    public static bool IsEnabled => !SuppressForCapture && IsSupported && SettingsProfile.Get("WindowAcrylic", 0) == 1;

    public static void Save(bool enabled) => SettingsProfile.Save("WindowAcrylic", enabled ? 1 : 0);

    public static bool Apply(Window window, bool enabled, bool light, CornerStyle corners)
    {
        if (!IsSupported || window.AllowsTransparency)
            return false;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        ApplyTheme(window, light);

        if (enabled)
        {
            window.Background = Brushes.Transparent;
            if (PresentationSource.FromVisual(window) is HwndSource { CompositionTarget: { } target })
                target.BackgroundColor = Colors.Transparent;

            if (WindowChrome.GetWindowChrome(window) is { } chrome)
                chrome.GlassFrameThickness = new Thickness(-1);

            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            var extendHr = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            var backdrop = DwmsbtTransientWindow;
            var backdropHr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));

            ApplyCorners(window, corners);

            if (extendHr != 0 || backdropHr != 0)
            {
                Logger.Warn($"WindowBackdrop: DWM acrylic apply returned extend=0x{extendHr:X8}, backdrop=0x{backdropHr:X8}.");
                return false;
            }

            return true;
        }
        else
        {
            var backdrop = DwmsbtNone;
            var backdropHr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));

            if (WindowChrome.GetWindowChrome(window) is { } chrome)
                chrome.GlassFrameThickness = new Thickness(0);

            var margins = new Margins { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            var extendHr = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            if (PresentationSource.FromVisual(window) is HwndSource { CompositionTarget: { } target })
                target.BackgroundColor = light ? Colors.White : Colors.Black;

            if (backdropHr != 0 || extendHr != 0)
                Logger.Warn($"WindowBackdrop: DWM acrylic clear returned backdrop=0x{backdropHr:X8}, extend=0x{extendHr:X8}.");

            return true;
        }
    }

    public static void ApplyTheme(Window window, bool light)
    {
        if (!IsSupported || window.AllowsTransparency)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        var dark = light ? 0 : 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    public static void ApplyCorners(Window window, CornerStyle corners)
    {
        if (!IsSupported || window.AllowsTransparency)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        var preference = corners switch
        {
            CornerStyle.Square => DwmwcpDoNotRound,
            CornerStyle.Soft => DwmwcpRoundSmall,
            _ => DwmwcpRound
        };
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }
}
