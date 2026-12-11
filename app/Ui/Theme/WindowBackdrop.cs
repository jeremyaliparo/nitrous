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
/// Classic behind-window Gaussian blur via <c>SetWindowCompositionAttribute</c>
/// (<c>ACCENT_ENABLE_BLURBEHIND</c>) on Windows 10 and 11. Requires a non-layered window
/// (<c>AllowsTransparency = false</c>) so WPF stays on the hardware Direct3D path, and pauses
/// during Win32 drag/resize (<c>WM_ENTERSIZEMOVE</c> / <c>WM_EXITSIZEMOVE</c>) to avoid stutter.
/// </summary>
internal static partial class WindowBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;

    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmwcpRoundSmall = 3;

    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableBlurBehind = 3;

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [LibraryImport("user32.dll")]
    private static partial int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins pMarInset);

    /// <summary>Disabled during offscreen --screenshot capture so exported PNGs stay crisp and opaque.</summary>
    public static bool SuppressForCapture { get; set; }

    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240);

    public static bool IsEnabled => !SuppressForCapture && IsSupported && SettingsProfile.Get("WindowBlur", 0) == 1;

    public static void Save(bool enabled) => SettingsProfile.Save("WindowBlur", enabled ? 1 : 0);

    private static unsafe bool SetAccentPolicy(IntPtr hwnd, int accentState)
    {
        var policy = new AccentPolicy { AccentState = accentState };
        var data = new WindowCompositionAttributeData
        {
            Attribute = WcaAccentPolicy,
            Data = (IntPtr)(&policy),
            SizeOfData = sizeof(AccentPolicy)
        };
        return SetWindowCompositionAttribute(hwnd, ref data) != 0;
    }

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
            var accentOk = SetAccentPolicy(hwnd, AccentEnableBlurBehind);

            ApplyCorners(window, corners);

            if (extendHr != 0 || !accentOk)
                Logger.Warn($"WindowBackdrop: blur apply returned extend=0x{extendHr:X8}, accent={accentOk}.");

            return accentOk;
        }
        else
        {
            var accentOk = SetAccentPolicy(hwnd, AccentDisabled);

            if (WindowChrome.GetWindowChrome(window) is { } chrome)
                chrome.GlassFrameThickness = new Thickness(0);

            var margins = new Margins { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            var extendHr = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            if (PresentationSource.FromVisual(window) is HwndSource { CompositionTarget: { } target })
                target.BackgroundColor = light ? Colors.White : Colors.Black;

            if (!accentOk || extendHr != 0)
                Logger.Warn($"WindowBackdrop: blur clear returned accent={accentOk}, extend=0x{extendHr:X8}.");

            return true;
        }
    }

    public static void SetPaused(Window window, bool paused)
    {
        if (!IsSupported || window.AllowsTransparency)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        _ = SetAccentPolicy(hwnd, paused ? AccentDisabled : AccentEnableBlurBehind);
    }

    public static void HandleDragMessage(Window window, int message)
    {
        if (message == WmEnterSizeMove)
            SetPaused(window, true);
        else if (message == WmExitSizeMove)
            SetPaused(window, false);
    }

    public static void ApplyTheme(Window window, bool light)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || window.AllowsTransparency)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        var dark = light ? 0 : 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    public static void ApplyCorners(Window window, CornerStyle corners)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || window.AllowsTransparency)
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
