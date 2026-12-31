using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Theme;
using Nitrous.Ui.Desktop.Pages;

using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;

namespace Nitrous.Ui.Desktop;

/// <summary>
/// The desktop dashboard: the blueprint's 1280 x 820 shell. Opt-in from the tray; the compact card
/// is still the default and is untouched by this window.
///
/// It owns its own <see cref="DashboardViewModel"/> and its own timer, so it can be open while the
/// compact dashboard is closed and vice versa. The Display and TrueHarmony cards share their logic
/// with the compact window through <see cref="DisplaySection"/> and <see cref="SoundSection"/>.
/// </summary>
public sealed partial class DesktopDashboard : Window
{
    private readonly DisplaySection _display;
    private readonly SoundSection _sound;
    private readonly DispatcherTimer _tick;

    // SILICON, LIGHT and SETUP are built on first navigation. Parsing all four pages with the
    // window was the largest part of the launch burst, and most sessions never open SETUP.
    private SiliconPage? _silicon;
    private LightPage? _light;
    private SetupPage? _setup;
    private ScenesPage? _scenes;

    private int _page;
    private bool _wasMinimized;
    private bool _restoreMaximized;
    private long _restoredFromMinimizeAt;
    private const long RestoreMaximizedGuardMs = 500;

    private string _lastActiveSceneId = "";
    private bool _keyboardAvailable;
    private bool _keepAwakeLoading;
    private bool _overdriveLoading = true;
    private bool _overdriveBusy;
    private bool _overdriveAvailable;
    private bool _coolBoostAvailable;
    private bool? _coolBoostOn;
    private bool _coolBoostLoading;

    private double _temperatureHoverX = double.NaN;
    private int _opacity;
    private readonly WindowFadeController _windowFade = new();
    private bool _isCapture;
    private bool _fadeInPending;
    private bool _closeFadeActive;
    private bool _closeFadeDone;

    public DesktopDashboard()
    {
        InitializeComponent();

        _opacity = Math.Clamp(SettingsProfile.Get("WindowOpacity", 100), 90, 100);

        // With zero glass, WindowChrome installs a rectangular HWND region. A thin glass
        // margin lets DWM shape the window while the WPF background still fills it.
        if (SupportsNativeCorners && System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
            chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);

        // A model with no lighting controller gets no LIGHT tab, exactly as on the compact card:
        // a page that can only say it cannot do anything invites a click that never works.
        _keyboardAvailable = KeyboardLighting.IsAvailable();
        if (!_keyboardAvailable) NavKeyboardBtn.Visibility = Visibility.Collapsed;

        // The toast/tray lists never change while the app runs; only their selection does, and they
        // belong to the SETUP page, which fills them when it is first built.
        var vm = new DashboardViewModel();
        vm.PowerModeSwitchCompleted += OnPowerModeSwitchCompleted;
        vm.GpuTuningApplied += OnVmGpuTuningApplied;
        vm.PropertyChanged += OnVmPropertyChanged;
        DataContext = vm;
        TemperatureSmoothPlot.HoverFrameTick += (_, _) => RefreshTemperatureHover(forceText: false);

        _display = new DisplaySection(DisplaySelectBox, RefreshModeBox, DisplaySelectRow, DisplayCurrentText);
        _sound = new SoundSection(SoundPresetBox, SoundCurrentText, SoundOutputHint,
            shown => SoundCardHost.Visibility = shown ? Visibility.Visible : Visibility.Collapsed);

        // Once a second is enough for every readout on these pages: the sample behind them only
        // changes every two seconds, and the tick itself costs CPU and a repaint.
        _tick = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000)
        };
        _tick.Tick += (_, _) =>
        {
            RefreshProfileState();
            UpdateStatusBar();
            RefreshDashStatus();

            if (Vm is { } syncVm) syncVm.SyncChargeOnceFromSettings();

            // Keyed on mode and power source, so this only re-reads when one of them changes.
            if (Vm is { } profileVm) _silicon?.RefreshCpuLimits(profileVm.ActivePowerProfile);

            // The SETUP categories that follow state another process can change (the microphone
            // guard and the app rule the tray applied) are refreshed only while they are open.
            if (_page == 3) _scenes?.Tick();
            if (_page == 4) _setup?.Tick();
        };

        // Everything that costs CPU starts once the first frame is on screen: the tick, the
        // firmware polling and the background scans. That is the difference between a startup
        // spike and a startup.
        ContentRendered += (_, _) =>
        {
            if (_fadeInPending)
            {
                _fadeInPending = false;
                var hwnd = new WindowInteropHelper(this).Handle;
                var targetAlpha = (byte)Math.Round(_opacity * 255 / 100.0);
                _windowFade.Start(
                    0,
                    targetAlpha,
                    showing: true,
                    alpha => SetLayeredAlpha(hwnd, alpha),
                    () =>
                    {
                        SetDwmTransitionsSuppressed(hwnd, false);
                        ApplyWindowOpacity(_opacity);
                    });
            }

            Vm?.Start();
            if (!_tick.IsEnabled) _tick.Start();
        };

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        PreviewKeyDown += Window_PreviewKeyDown;

        SystemEvents.PowerModeChanged += OnPowerChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_page != 4 || Keyboard.Modifiers != ModifierKeys.Control || e.Key != Key.F)
            return;
        if (Keyboard.FocusedElement is Nitrous.Ui.Controls.HotkeyCaptureBox ||
            e.OriginalSource is Nitrous.Ui.Controls.HotkeyCaptureBox)
            return;

        _setup?.FocusSearch();
        e.Handled = true;
    }

    private DashboardViewModel? Vm => DataContext as DashboardViewModel;

    /// <summary>Switches page for <see cref="UiCapture"/>; the only caller outside the rail.</summary>
    internal void ShowPageForCapture(string page)
    {
        _isCapture = true;
        var key = page.ToLowerInvariant();

        // "desktop-dash-nolight" renders the rail a model without a lighting controller gets.
        if (key.Contains("nolight"))
        {
            _keyboardAvailable = false;
            NavKeyboardBtn.Visibility = Visibility.Collapsed;
            ShowPage(0);
            return;
        }

        // "desktop-dash-windowed" restores the window so the windowed chrome can be checked.
        if (key.Contains("windowed")) WindowState = WindowState.Normal;

        ShowPage(key.Contains("silicon") ? 1 : key.Contains("light") ? 2 : key.Contains("scene") ? 3 : key.Contains("setup") ? 4 : 0);

        // "desktop-scenes-editor" opens the editor on the first scene, for the site shot.
        if (key.Contains("editor")) _scenes?.ShowEditorForCapture();

        // "desktop-light-area" opens the Area preset, which is otherwise a click away.
        if (_light is { } light)
        {
            if (key.Contains("area")) light.ShowArea(key.Contains("logo"));
            if (key.Contains("sync")) light.EnableScreenSync();
        }

        // "desktop-setup-keys" and friends open that SETUP category.
        if (_setup is { } setup && (key.Contains("setup") || key.Contains("theme") || key.Contains("sound")))
        {
            setup.SelectCategory(
                key.Contains("theme") ? "theme" :
                key.Contains("about") ? "about" :
                key.Contains("sound") ? "sound" :
                key.Contains("keys") ? "keys" :
                key.Contains("system") ? "system" : "power");
            if (key.Contains("overlay"))
                setup.ScrollToOverlayForCapture();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // This window is the desktop mode, so the tray opens it again next time.
        DashboardModes.Set(true);

        TitleVersionText.Text = UpdateManager.CurrentVersion;

        // Testers' scrolling reports hinge on this: tier 2 is hardware, 0 is the software rasteriser.
        Logger.Info($"Render: tier {System.Windows.Media.RenderCapability.Tier >> 16}, requested opacity {_opacity}%.");
        ApplyDesktopScale(SettingsProfile.Get("UiScale", 100));
        ApplyScrollbars(SettingsProfile.Get("ShowScrollbars", 1) == 1);
        ApplyCardVisibility();

        _keepAwakeLoading = true;
        BtnKeepAwake.IsChecked = SettingsManager.Get("KeepAwake", 0) == 1;
        _keepAwakeLoading = false;

        // The pin is per mode: the compact card keeps its own IsPinned, so pinning this window does
        // not pin the card (and vice versa).
        Topmost = SettingsManager.Get("DesktopIsPinned", false);
        RestoreWindow();

        // The desktop dashboard opens full screen unless the user left it restored, in which case
        // the saved size is used and the title bar is draggable again. This cannot move to the
        // constructor: WPF refuses Show() with ShowActivated false and Maximized set, which is
        // exactly what the capture path needs.
        WindowState = SettingsManager.Get("DesktopMaximized", 1) == 1
            ? WindowState.Maximized
            : WindowState.Normal;
        _restoreMaximized = WindowState == WindowState.Maximized;

        StateChanged += (_, _) => { UpdateChrome(); OnWindowStateChanged(); };
        // Snap and unsnap can change the bounds while WindowState stays Normal.
        SizeChanged += (_, _) =>
        {
            if (_opacity < 100 && WindowState == WindowState.Normal) ApplyWindowOpacity(_opacity);
        };
        UpdateChrome();

        _display.Sync();
        SyncOverdrive();
        _sound.Initialize();

        ShowPage(0);
        RefreshProfileState();
        RefreshCoolBoost();
        RefreshCpuPowerCapText();
        UpdateStatusBar();

        // The health line is a battery-class read, so it is loaded once, off the UI thread.
        if (Vm is { } vm) _ = vm.LoadBatteryHealthAsync();

        // The model name is a P/Invoke and a WMI query; keep it off the UI thread.
        var unknownModel = Loc.T("Unknown System");
        _ = Task.Run(() =>
        {
            var model = SystemInfoManager.GetSystemModel();
            var title = string.IsNullOrWhiteSpace(model) ||
                        model.Equals("Unknown System", StringComparison.OrdinalIgnoreCase) ||
                        model.Equals(unknownModel, StringComparison.OrdinalIgnoreCase)
                ? unknownModel
                : Loc.F("The {0}", model);

            Dispatcher.InvokeAsync(() => SystemModelText.Text = title);
        });

        if (Vm is { GpuAwake: true, GpuThermalTargetNow: 0 } && !GpuPowerState.IsAsleep)
            RefreshGpuThermal();

        ThemeManager.Changed += OnThemeChanged;
        NavHost.SizeChanged += (_, _) => MoveNavIndicator();
    }

    private void OnThemeChanged()
    {
        ApplyWindowCaptionColor();
        ApplyNavColours();
        InvalidateDashPill();
        RefreshProfileState();
        Vm?.RefreshAccentColours();
    }

    // --- window geometry ----------------------------------------------------------------------

    /// <summary>
    /// A WindowChrome window is maximised to the monitor inflated by the resize border, not to the
    /// work area: at 125% that put the client at (-7,-7)-(2567,1447), so the 2 px rail indicator fell
    /// off the left edge and the status bar sat behind the taskbar. Clamping the maximised rect to
    /// the monitor's work area is what the default window frame does.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(WindowMessage);
        if (!_isCapture && WindowTransitionSettings.EffectiveEnabled)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetDwmTransitionsSuppressed(hwnd, true);
                SetLayeredAlpha(hwnd, 0);
                _fadeInPending = true;
            }
        }
        else
        {
            ApplyWindowOpacity(_opacity);
        }
        ApplyWindowCorners(CornerStyles.Current);

        if (!SupportsNativeCorners) return;

        // The glass frame can expose DWM's default white fill before WPF presents a resized frame.
        // Keep immersive rendering enabled and let the Nitrous palette supply the caption color.
        ApplyWindowCaptionColor();
    }

    private static bool SupportsNativeCorners => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    internal void ApplyWindowCorners(CornerStyle style)
    {
        if (!SupportsNativeCorners) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var preference = style switch
        {
            CornerStyle.Square => DwmWindowCornerPreference.DoNotRound,
            CornerStyle.Soft => DwmWindowCornerPreference.RoundSmall,
            _ => DwmWindowCornerPreference.Round
        };

        SetDwmFrameAttribute(hwnd, DwmwaWindowCornerPreference, (int)preference);
    }

    private void ApplyWindowCaptionColor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // The DWM frame follows the active theme, so this runs before the brush lookup.
        SetDwmFrameAttribute(hwnd, DwmwaUseImmersiveDarkMode, ThemeManager.IsLight ? 0 : 1);

        if (TryFindResource("Bg1Brush") is not SolidColorBrush background) return;

        var color = background.Color;
        var colorRef = color.R | (color.G << 8) | (color.B << 16);
        SetDwmFrameAttribute(hwnd, DwmwaCaptionColor, colorRef);
    }

    private static void SetDwmFrameAttribute(IntPtr hwnd, int attribute, int value)
    {
        if (!SupportsNativeCorners || hwnd == IntPtr.Zero) return;

        var result = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        if (result != 0)
            Logger.Warn($"Dashboard: could not set DWM frame attribute {attribute} (HRESULT 0x{result:X8}).");
    }

    private const int DwmwaTransitionsForceDisabled = 3;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaCaptionColor = 35;

    private static void SetDwmTransitionsSuppressed(IntPtr hwnd, bool suppress) =>
        SetDwmFrameAttribute(hwnd, DwmwaTransitionsForceDisabled, suppress ? 1 : 0);

    private enum DwmWindowCornerPreference
    {
        DoNotRound = 1,
        Round = 2,
        RoundSmall = 3
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int size);

    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MaxPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public MaxPoint Reserved;
        public MaxPoint MaxSize;
        public MaxPoint MaxPosition;
        public MaxPoint MinTrackSize;
        public MaxPoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public MonitorRect Monitor;
        public MonitorRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo) return IntPtr.Zero;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return IntPtr.Zero;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;

        var minMax = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMax.MaxPosition.X = info.Work.Left - info.Monitor.Left;
        minMax.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
        minMax.MaxSize.X = info.Work.Right - info.Work.Left;
        minMax.MaxSize.Y = info.Work.Bottom - info.Work.Top;
        Marshal.StructureToPtr(minMax, lParam, false);

        // Handled: WindowChrome's own hook would inflate the rect again.
        handled = true;
        return IntPtr.Zero;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closeFadeDone && !_isCapture && WindowTransitionSettings.EffectiveEnabled &&
            IsVisible && WindowState != WindowState.Minimized)
        {
            e.Cancel = true;
            if (_closeFadeActive) return;

            _closeFadeActive = true;
            var hwnd = new WindowInteropHelper(this).Handle;
            var startAlpha = _windowFade.IsActive
                ? _windowFade.CurrentAlpha
                : (byte)Math.Round(_opacity * 255 / 100.0);
            _windowFade.Cancel();
            SetDwmTransitionsSuppressed(hwnd, true);
            _windowFade.Start(
                startAlpha,
                0,
                showing: false,
                alpha => SetLayeredAlpha(hwnd, alpha),
                () =>
                {
                    _closeFadeDone = true;
                    _closeFadeActive = false;
                    SetDwmTransitionsSuppressed(hwnd, false);
                    Close();
                });
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _windowFade.Cancel();
        _tick.Stop();
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        ThemeManager.Changed -= OnThemeChanged;
        if (DataContext is DashboardViewModel vm)
        {
            vm.PowerModeSwitchCompleted -= OnPowerModeSwitchCompleted;
            vm.GpuTuningApplied -= OnVmGpuTuningApplied;
            vm.PropertyChanged -= OnVmPropertyChanged;
        }

        // The restored bounds, not the maximised ones: a maximised window's size is the screen's,
        // and saving it would make the next restore open at screen size. RestoreBounds is empty
        // while a window has never been restored, so a missing value falls back to the design size.
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        var width = double.IsNaN(bounds.Width) || bounds.Width < 100 ? 1280 : bounds.Width;
        var height = double.IsNaN(bounds.Height) || bounds.Height < 100 ? 820 : bounds.Height;

        // _opacity is the source of truth; reading the slider here wrote its unset 90 minimum on
        // anyone who never opened the Theme page.
        SettingsProfile.Save("WindowOpacity", _opacity);
        SettingsManager.Save("DesktopMaximized", WindowState == WindowState.Maximized ? 1 : 0);
        SettingsManager.Save("DesktopWidth", (int)Math.Round(width));
        SettingsManager.Save("DesktopHeight", (int)Math.Round(height));

        if (!double.IsNaN(bounds.Left) && !double.IsNaN(bounds.Top) && bounds.Left > -10000 && bounds.Top > -10000)
        {
            SettingsManager.Save("DesktopLeft", (int)Math.Round(bounds.Left));
            SettingsManager.Save("DesktopTop", (int)Math.Round(bounds.Top));
        }

        (DataContext as DashboardViewModel)?.Dispose();
        _activeCurveWindow?.Close();
    }

    // --- window ------------------------------------------------------------------------------

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Full-screen while maximised: the title bar is not a caption, so the window cannot be dragged
    /// away from where it belongs. Restored, it becomes an ordinary window again, with a draggable
    /// title bar, and the maximise button offers "restore" while maximised.
    /// </summary>
    private void UpdateChrome()
    {
        var maximized = WindowState == WindowState.Maximized;

        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.CaptionHeight = maximized ? 0 : 46;

            // At the screen edge there is nothing to resize, and a 6 px resize border is exactly the
            // corner a pointer flung at the top right lands on - where the close button has to be
            // reachable, as it is on a standard frame.
            chrome.ResizeBorderThickness = new Thickness(maximized ? 0 : 6);
        }

        // The 1 px frame is part of the window when restored. Maximised it sits on the screen edge,
        // where all it does is own the corner pixel the close button needs.
        Root.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);

        if (BtnMaximize is not null)
            BtnMaximize.ToolTip = maximized ? Loc.T("Restore") : Loc.T("Maximise");

        // Changing the window state can reset the extended style the opacity rides on.
        ApplyWindowOpacity(_opacity);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>This window's own pin, so the card and the desktop can be pinned apart.</summary>
    private void Pin_Toggled(object sender, RoutedEventArgs e)
    {
        SettingsManager.Save("DesktopIsPinned", Topmost ? 1 : 0);
        if (IsLoaded) IconMotion.PlayOn(BtnPinTop);
    }

    private void RestoreWindow()
    {
        var work = SystemParameters.WorkArea;

        Width = Math.Clamp(SettingsManager.Get("DesktopWidth", 1280), MinWidth, Math.Max(MinWidth, work.Width));
        Height = Math.Clamp(SettingsManager.Get("DesktopHeight", 820), MinHeight, Math.Max(MinHeight, work.Height - 16));

        var left = SettingsManager.Get("DesktopLeft", int.MinValue);
        var top = SettingsManager.Get("DesktopTop", int.MinValue);

        if (left == int.MinValue || top == int.MinValue)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        // A point that no longer falls on a screen (a disconnected monitor) gets centred instead.
        var onScreen = left >= work.Left - Width + 80 && left <= work.Right - 80 &&
                       top >= work.Top && top <= work.Bottom - 40;

        if (!onScreen)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
    }

    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var live = IsVisible && WindowState != WindowState.Minimized;
        Vm?.SetTelemetryEnabled(live);
        ScopeGpuTelemetry();
        UpdateStatusBar();
    }

    /// <summary>
    /// Minimising does not raise IsVisibleChanged, so the dashboard used to keep polling the
    /// firmware and repainting at 2 Hz while it sat in the taskbar. Nothing is visible to update,
    /// so both stop until it comes back.
    /// </summary>
    private void OnWindowStateChanged()
    {
        if (WindowState == WindowState.Minimized)
        {
            _tick.Stop();
            Vm?.SetTelemetryEnabled(false);
            _wasMinimized = true;
            if (_page == 2) _light?.OnHidden();
            return;
        }

        // SW_RESTORE clears both minimise and maximise, and a shell can send a second restore
        // queued behind the first (one taskbar click, two SC_RESTOREs): coming back to Normal
        // straight from minimised/maximised, or within the guard window after that restore,
        // was never a deliberate un-maximise.
        if (ShouldRestoreMaximized(WindowState, _restoreMaximized, _wasMinimized,
                _restoredFromMinimizeAt == 0 ? long.MaxValue : Environment.TickCount64 - _restoredFromMinimizeAt))
        {
            WindowState = WindowState.Maximized;
            return;
        }

        if (!_tick.IsEnabled) _tick.Start();
        if (_wasMinimized)
        {
            _wasMinimized = false;
            _restoredFromMinimizeAt = Environment.TickCount64;
            if (_page == 2) _light?.OnShown();
        }
        Vm?.SetTelemetryEnabled(IsVisible);
        UpdateStatusBar();
        _restoreMaximized = WindowState == WindowState.Maximized;
    }

    private void Window_Activated(object sender, EventArgs e)
    {
        // The DTS preset follows the audio jack, so it is re-read whenever the window comes back.
        _sound.Refresh();
        RefreshProfileState();
        UpdateStatusBar();
    }

    private void OnPowerChanged(object? sender, PowerModeChangedEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            RefreshProfileState();
            RefreshCpuPowerCapText();
            _sound.Refresh();

            if (e.Mode == PowerModes.Resume)
            {
                Vm?.ResetCpuPowerSampler();
                ScheduleResumeSettle();
            }
        });

    /// <summary>After resume the firmware/PawnIO state settles late; force a fresh limits read then.</summary>
    private void ScheduleResumeSettle()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            try
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (Vm is { } vm) _silicon?.RefreshCpuLimitsForce(vm.ActivePowerProfile);
                    RefreshCpuPowerCapText();
                    _sound.Refresh();
                });
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    private void OnDisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            _display.Sync();
            SyncOverdrive();
        });

    // --- navigation --------------------------------------------------------------------------

    private void NavDashBtn_Click(object sender, RoutedEventArgs e) => ShowPage(0);
    private void NavGpuBtn_Click(object sender, RoutedEventArgs e) => ShowPage(1);
    private void NavKeyboardBtn_Click(object sender, RoutedEventArgs e) => ShowPage(2);
    private void NavScenesBtn_Click(object sender, RoutedEventArgs e) => ShowPage(3);
    private void NavSetBtn_Click(object sender, RoutedEventArgs e) => ShowPage(4);

    private void GotoSilicon_Click(object sender, RoutedEventArgs e) => ShowPage(1);

    /// <summary>The SILICON anchor chips scroll the page to the column they name.</summary>
    private void GotoBattery_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(4);
        _setup?.SelectCategory("power");
    }

    private async void ChargeOnce_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.ToggleChargeOnceAsync();
    }

    private UIElement PageAt(int index) => index switch
    {
        1 => Silicon,
        2 => Lighting,
        3 => Scenes,
        4 => Setup,
        _ => DashPage
    };

    /// <summary>
    /// Slides a page in from <paramref name="from"/> pixels. A transform, not an opacity fade: a
    /// layer over a whole page costs a render target per frame, and 14 px of travel reads the same
    /// with none of that.
    /// </summary>
    private static void SlidePageIn(UIElement page, double from) =>
        UiTransitions.SlideX(page, from, 170);

    private void ShowPage(int index)
    {
        // LIGHT does not exist on a model without a lighting controller.
        if (index == 2 && !_keyboardAvailable) index = 0;

        var previous = _page;
        _page = index;

        DashPage.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;

        // The three later pages are built here, on first navigation, and only then: the parse and
        // the first layout of a page is the expensive part of opening it.
        if (index == 1) Silicon.Visibility = Visibility.Visible;
        else if (_silicon is not null) _silicon.Visibility = Visibility.Collapsed;

        if (index == 2) Lighting.Visibility = Visibility.Visible;
        else if (_light is not null) _light.Visibility = Visibility.Collapsed;

        if (index == 3) Scenes.Visibility = Visibility.Visible;
        else if (_scenes is not null) _scenes.Visibility = Visibility.Collapsed;

        if (index == 4) Setup.Visibility = Visibility.Visible;
        else if (_setup is not null) _setup.Visibility = Visibility.Collapsed;

        // The category slide starts in this frame. ShowCategory is deferred for its firmware reads,
        // and starting the slide there instead left the content parked at the offset for ~60 ms -
        // a pop and then a slide, which reads as a bounce.
        if (index == 4) _setup?.PrepareSlide(14);
        ApplyNavColours();
        ScopeGpuTelemetry();

        // The incoming page slides the short way from the direction of travel; the outgoing page is
        // gone, so this reads as the content moving rather than a hard swap. SETUP is the exception:
        // its category rail is part of the page and must not travel, so only the category's content
        // animates, inside ShowCategory.
        if (index != previous && index != 4) SlidePageIn(PageAt(index), index > previous ? 14 : -14);

        // Leaving LIGHT is just stopping a timer; everything that reads or builds waits until the
        // new page has painted, so a slow firmware or NVML read can never hold up the click.
        if (index != 2) _light?.OnHidden();

        var target = index;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (target != _page) return;

            if (target == 1) _silicon?.OnShown();
            if (target == 2) _light?.OnShown();
            if (target == 3) _scenes?.OnShown();
            if (target == 4) _setup?.ShowCategory();

            if (target != 0) return;

            RefreshDashStatus();
            RefreshCpuPowerCapText();

            // Reading the thermal target can wake a sleeping dGPU, so it is only asked for when the
            // card can show a real number.
            if (Vm is { GpuAwake: true, GpuThermalTargetNow: 0 } && !GpuPowerState.IsAsleep)
                RefreshGpuThermal();
        }));
    }

    private void ApplyNavColours()
    {
        var icons = new[] { NavDashIcon, NavGpuIcon, NavKeyboardIcon, NavScenesIcon, NavSetIcon };
        var labels = new[] { NavDashText, NavGpuText, NavKeyboardText, NavScenesText, NavSetText };
        var buttons = new[] { NavDashBtn, NavGpuBtn, NavKeyboardBtn, NavScenesBtn, NavSetBtn };

        for (var i = 0; i < icons.Length; i++)
        {
            var active = i == _page;
            var key = active ? "AccentBrush" : "TextMutedBrush";

            icons[i].SetResourceReference(System.Windows.Shapes.Shape.FillProperty, key);
            labels[i].SetResourceReference(Nitrous.Ui.Controls.TrackedTextBlock.ForegroundProperty, key);

            // Tag, not Background/BorderBrush: the style's hover trigger has to be able to win.
            buttons[i].Tag = active ? "active" : null;
        }

        MoveNavIndicator();
    }

    private bool _navIndicatorPlaced;

    /// <summary>
    /// The 2 px rail indicator travels to the active item instead of a bar blinking at each one.
    /// Placed without animation the first time, because the rail has no layout yet on the first page.
    /// </summary>
    private void MoveNavIndicator()
    {
        var buttons = new[] { NavDashBtn, NavGpuBtn, NavKeyboardBtn, NavScenesBtn, NavSetBtn };
        if (_page < 0 || _page >= buttons.Length) return;

        var button = buttons[_page];
        if (button.ActualHeight < 1 || NavHost.ActualHeight < 1)
        {
            NavIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        var top = button.TranslatePoint(new Point(0, 0), NavHost).Y + 8;
        NavIndicator.Visibility = Visibility.Visible;
        NavIndicator.Height = Math.Max(8, button.ActualHeight - 16);

        if (!_navIndicatorPlaced || !UiTransitionSettings.EffectiveEnabled)
        {
            _navIndicatorPlaced = true;
            NavIndicatorShift.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorShift.Y = top;
            return;
        }

        NavIndicatorShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(NavIndicatorShift.Y, top, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ArgusEase.Move
            });
    }

    private void ScopeGpuTelemetry()
    {        var live = IsVisible && WindowState != WindowState.Minimized;
        Vm?.SetGpuTelemetryActive(live && _page is 0 or 1);
        Vm?.SetCpuTelemetryActive(live && _page == 1);
        Vm?.RefreshHistoryFromTray();
    }

    // --- status bar and dashboard rows -------------------------------------------------------

    private void UpdateStatusBar()
    {
        if (StatusLed is null) return;

        var live = IsVisible && WindowState != WindowState.Minimized;
        StatusLed.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, live ? "SuccessBrush" : "TextDimBrush");
        StatusLedText.Text = live ? Loc.T("LIVE") : Loc.T("PAUSED");

        var vm = Vm;
        var nvml = live && _page is 0 or 1 && vm is { DeepGpuTelemetry: true, GpuAsleep: false };
        StatusNvmlText.Text = nvml ? Loc.T("NVML active") : Loc.T("NVML idle");

        if (vm is null) return;

        StatusSampleText.Text = vm.LastSampleAt == default
            ? Loc.T("last sample --")
            : Loc.F("last sample {0:0.0} s", (DateTime.Now - vm.LastSampleAt).TotalSeconds);

        StatusGpuText.Text = vm.GpuAsleep ? Loc.T("dGPU D3") : Loc.T("dGPU awake");
    }

    /// <summary>
    /// The power pill, the mode and fan tiles, and the read-only rows. Runs twice a second so a
    /// change made by the tray or a hotkey shows up here without reopening the window.
    /// </summary>
    /// <summary>Parsed once: this ran twice a second inside the update tick.</summary>
    private static readonly Geometry AcPillIcon = Geometry.Parse(
        "M16,7V3H14V7H10V3H8V7C8,10 9.79,11.4 11,11.83V16H13V11.83C14.21,11.4 16,10 16,7M10,18H14V22H10V18Z");

    private static readonly Geometry BatteryPillIcon = Geometry.Parse(
        "M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z");

    private bool? _pillOnline;
    private PowerProfile? _lastCpuPowerRefreshMode;
    private bool? _lastCpuPowerRefreshOnline;

    private void OnVmGpuTuningApplied() => RefreshGpuThermal();

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Wake (true->false) or a profile switch can change the live cap/thermal; re-read both
        // (RefreshGpuThermal never touches NVAPI while asleep). Also refresh the DASH texts.
        if (e.PropertyName is nameof(DashboardViewModel.GpuAsleep) or nameof(DashboardViewModel.ActivePowerProfile))
        {
            RefreshGpuThermal();
            if (Dispatcher.CheckAccess()) RefreshDashStatus();
        }
    }

    private void OnPowerModeSwitchCompleted()
    {
        if (Dispatcher.CheckAccess())
            RefreshAfterModeChange();
        else if (!Dispatcher.HasShutdownStarted)
            Dispatcher.InvokeAsync(RefreshAfterModeChange);
    }

    private void RefreshAfterModeChange()
    {
        RefreshProfileState();
        RefreshCpuPowerCapText();
        _sound.Refresh();
    }

    /// <summary>Shows the NVIDIA App hotkey next to its button on SILICON, as the compact page does.</summary>
    private void RefreshNvidiaHotkeyText()
    {
        if (Vm is not { } vm) return;

        var binding = SettingsManager.Get("Hotkey_NvidiaApp", "");
        vm.NvidiaHotkeyText = string.IsNullOrWhiteSpace(binding)
            ? string.Empty
            : Loc.F("Hotkey: {0}", HotkeyBinding.Format(binding));
    }

    private static void SelectRadio(System.Windows.Controls.RadioButton target)
    {
        if (target.IsChecked != true) target.IsChecked = true;
    }

    private void RefreshProfileState()
    {
        if (DashPowerPillBorder is null || Vm is not { } vm) return;

        RefreshNvidiaHotkeyText();

        var online = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                     System.Windows.Forms.PowerLineStatus.Online;

        // Only the four figures below change between ticks; the pill is rebuilt on a change only,
        // and again after a theme change (which swaps the brushes it holds).
        if (_pillOnline != online)
        {
            var changed = _pillOnline.HasValue;
            _pillOnline = online;

            // Calm semantic dot: green on AC power, amber on battery (no red alarm for AC).
            var dotKey = online ? "SuccessBrush" : "WarnBrush";
            var label = online ? Loc.T("AC power") : Loc.T("Battery");
            DashPowerPillDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotKey);
            DashPowerPillText.Text = label;
            if (DashBatteryPillDot is not null) DashBatteryPillDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotKey);
            if (DashBatteryPillText is not null) DashBatteryPillText.Text = label;
            _ = changed;
        }

        var savedMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var mode = vm.ResolveSyncedPowerProfile(savedMode);
        SelectRadio(mode switch
        {
            PowerProfile.Eco => BtnPowerEco,
            PowerProfile.Quiet => BtnPowerQuiet,
            PowerProfile.Balanced => BtnPowerBal,
            PowerProfile.Turbo => BtnPowerTurbo,
            _ => BtnPowerPerf
        });
        vm.ActivePowerProfile = mode;
        vm.RefreshPowerAvailability(online);

        // Mode or AC/DC changed (this runs every tick): re-read the applied CPU cap and the
        // audio preset, which both follow the power state.
        if (_lastCpuPowerRefreshMode != mode || _lastCpuPowerRefreshOnline != online)
        {
            _lastCpuPowerRefreshMode = mode;
            _lastCpuPowerRefreshOnline = online;
            RefreshCpuPowerCapText();
            _sound.Refresh();
        }

        var fan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile parsed)
            ? parsed
            : FanProfile.Auto;

        SelectRadio(fan switch
        {
            FanProfile.Max => BtnFanMax,
            FanProfile.Medium => BtnFanCustom,
            _ => BtnFanAuto
        });
        vm.IsCustomFanEnabled = fan == FanProfile.Medium;
        vm.WhisperModeActive = WhisperMode.IsActiveFor(mode);
        UpdateCoolBoostVisibility();
    }

    /// <summary>Fills the DASH page's read-only rows from values Nitrous already holds.</summary>
    private void RefreshDashStatus()
    {
        if (DashCpuFanDuty is null || Vm is not { } vm) return;

        var fan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile parsed)
            ? parsed
            : FanProfile.Auto;

        var custom = fan == FanProfile.Medium;
        var curve = custom && vm.IsCurveModeEnabled;
        var modeLabel = curve ? Loc.T("Curve")
            : fan == FanProfile.Max ? Loc.T("Max")
            : custom ? Loc.T("Custom")
            : Loc.T("Auto");
        DashCpuFanMode.Text = modeLabel;
        DashGpuFanMode.Text = modeLabel;
        DashCpuFanDuty.Text = curve ? Loc.T("Curve") : custom ? $"{vm.CpuFanSpeed}%" : (fan == FanProfile.Max ? "100%" : Loc.T("auto"));
        DashGpuFanDuty.Text = curve ? Loc.T("Curve") : custom ? $"{vm.GpuFanSpeed}%" : (fan == FanProfile.Max ? "100%" : Loc.T("auto"));
        var showDuty = !vm.IsManualSliderEnabled;
        DashCpuFanDuty.Visibility = showDuty ? Visibility.Visible : Visibility.Collapsed;
        DashGpuFanDuty.Visibility = showDuty ? Visibility.Visible : Visibility.Collapsed;

        // The ramp and the curve are Custom-mode settings; in Auto or Max they are not in use.
        DashRampText.Text = custom ? Loc.T(vm.FanRampDown) : "\u2014";
        DashCurveText.Text = custom ? (curve ? Loc.T("On") : Loc.T("Off")) : "\u2014";

        RefreshDashScenes();

        DashChargeLimitText.Text = vm.ChargeLimit ? "80%" : Loc.T("Off");
        if (DashChargeLimitFill is not null) DashChargeLimitFill.Width = vm.ChargeLimit ? 54 : 0;
        _setup?.SetChargeLimitText(DashChargeLimitText.Text);

        var rule = SettingsManager.Get(AppProfileStore.ActiveKey, "");
        DashAppRuleText.Text = string.IsNullOrWhiteSpace(rule) ? Loc.T("No rule active") : rule;

        DashGpuThermalText.Text = vm.GpuThermalTargetNow > 0
            ? Loc.F("{0} {1}", TemperatureDisplay.Convert(vm.GpuThermalTargetNow), TemperatureDisplay.Unit)
            : Loc.T("Not set");

        DashGpuClockCapText.Text = vm.GpuClockCapNow > 0 ? Loc.F("{0} MHz", vm.GpuClockCapNow) : Loc.T("No cap");
    }

    private bool _dashScenesLoading;
    private string _lastDashScenesKey = "";

    private void RefreshDashScenes()
    {
        if (DashSceneBox is null) return;

        var scenes = SceneStore.Load();
        var activeId = SceneStore.ActiveId;
        var key = activeId + "|" + string.Join(",", scenes.Select(s => s.Id + ":" + s.Name));
        if (string.Equals(key, _lastDashScenesKey, StringComparison.Ordinal)) return;

        if (DashSceneBox.IsDropDownOpen)
        {
            _lastDashScenesKey = key;
            _lastActiveSceneId = activeId;
            return;
        }

        _lastDashScenesKey = key;
        _lastActiveSceneId = activeId;
        _dashScenesLoading = true;
        try
        {
            DashSceneBox.Items.Clear();
            DashSceneBox.Items.Add(new ComboBoxItem { Content = Loc.T("None"), Tag = "" });
            var selected = 0;
            for (var i = 0; i < scenes.Count; i++)
            {
                DashSceneBox.Items.Add(new ComboBoxItem { Content = scenes[i].Name, Tag = scenes[i].Id });
                if (scenes[i].Id == activeId) selected = i + 1;
            }
            DashSceneBox.SelectedIndex = selected;
        }
        finally
        {
            _dashScenesLoading = false;
        }
    }

    private void DashSceneBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashScenesLoading || DashSceneBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        if (string.IsNullOrEmpty(id))
        {
            SceneStore.SetActive("");
            _lastDashScenesKey = "";
            RefreshDashScenes();
            RefreshCpuPowerCapText();
            _sound.Refresh();
            return;
        }
        SceneStore.SetActive(id);
        _lastDashScenesKey = "";
        RefreshDashScenes();
        RefreshCpuPowerCapText();
        _sound.Refresh();
    }

    /// <summary>Fan-duty boxes commit on LostFocus/Enter only; reformatting shows the clamped value.</summary>
    private void FanInput_LostFocus(object sender, RoutedEventArgs e) =>
        ReformatFanInput(sender as System.Windows.Controls.TextBox);

    private void FanInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        ReformatFanInput(sender as System.Windows.Controls.TextBox);
        e.Handled = true;
    }

    private void ReformatFanInput(System.Windows.Controls.TextBox? box)
    {
        if (box is null || Vm is not { } vm) return;

        box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        box.Text = ReferenceEquals(box, CpuFanInput)
            ? vm.CpuFanSpeed.ToString()
            : vm.GpuFanSpeed.ToString();
    }

    private void RefreshCoolBoost()
    {
        _coolBoostAvailable = AcerWmiManager.CoolBoostSupported;

        // One WMI read, kept: the row is text, so it must not query the firmware twice a second.
        _coolBoostOn = _coolBoostAvailable ? AcerWmiManager.GetCoolBoost() : null;

        if (_coolBoostAvailable && _coolBoostOn is null)
        {
            _coolBoostAvailable = false;
            _coolBoostOn = null;
        }

        _coolBoostLoading = true;
        try
        {
            TogCoolBoost.IsChecked = _coolBoostOn == true;
        }
        finally
        {
            _coolBoostLoading = false;
        }

        UpdateCoolBoostVisibility();
        var footnoteVisibility = _coolBoostAvailable ? Visibility.Collapsed : Visibility.Visible;
        if (DashCoolBoostFootnote is not null)
            DashCoolBoostFootnote.Visibility = footnoteVisibility;
        if (DashCoolBoostDivider is not null)
            DashCoolBoostDivider.Visibility = footnoteVisibility;
    }

    private void UpdateCoolBoostVisibility()
    {
        CoolBoostCard.Visibility = _coolBoostAvailable && BtnFanMax.IsChecked != true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RefreshCpuPowerCapText()
    {
        if (DashCpuPowerText is null) return;

        if (DashCpuPowerLabel is not null)
            DashCpuPowerLabel.Text = PawnIo.HasAmdCpu ? Loc.T("CPU limits") : Loc.T("CPU PL1 / PL2");

        _ = Task.Run(() =>
        {
            string text;
            try
            {
                text = CpuPowerCap.ReadSummaryText();
            }
            catch (Exception ex)
            {
                text = "--";
                Logger.Warn("Desktop DASH: could not read the applied CPU power limits.", ex);
            }

            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (DashCpuPowerText is not null) DashCpuPowerText.Text = text;
                });
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    private void RefreshGpuThermal()
    {
        if (GpuPowerState.IsAsleep) return;

        _ = Task.Run(() =>
        {
            // Both reads return null/skip while asleep, so this never wakes the dGPU.
            var current = GpuThermalTarget.Read()?.Current ?? 0;
            var cap = GpuClockLimit.CurrentCapMhz() ?? 0;
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (Vm is not { } vm) return;
                    vm.GpuThermalTargetNow = current;
                    vm.GpuClockCapNow = cap;
                    vm.UpdateGpuLimitSummary();
                    RefreshDashStatus();
                });
            }
            catch (InvalidOperationException)
            {
                // The window closed between the read and the callback.
            }
        });
    }

    // --- title bar ----------------------------------------------------------------------------

    private void KeepAwake_Toggled(object sender, RoutedEventArgs e)
    {
        if (_keepAwakeLoading) return;

        var on = BtnKeepAwake.IsChecked == true;
        SettingsManager.Save("KeepAwake", on ? 1 : 0);
        KeepAwake.Apply(on);
        IconMotion.PlayOn(BtnKeepAwake);
    }

    // --- display ------------------------------------------------------------------------------

    private void DisplaySelect_Changed(object sender, SelectionChangedEventArgs e) =>
        _display.OnDisplayChanged();

    private void RefreshMode_Changed(object sender, SelectionChangedEventArgs e) =>
        _display.OnRateChanged();

    /// <summary>
    /// Reads the panel's overdrive support from the firmware. A panel with no overdrive, or one
    /// whose write was refused before, keeps the row hidden instead of showing a control that
    /// cannot do anything.
    /// </summary>
    private void SyncOverdrive()
    {
        var state = AcerWmiManager.GetLcdOverdrive();

        if (state is { Supported: true, On: true })
            SettingsManager.Save("LcdOverdriveRefused", 0);

        _overdriveAvailable = state is { Supported: true } &&
                              SettingsManager.Get("LcdOverdriveRefused", 0) != 1;

        _overdriveLoading = true;
        try
        {
            if (state is { Supported: true, On: var on })
                TogLcdOverdrive.IsChecked = on;

            LcdOverdriveRow.Visibility = _overdriveAvailable ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _overdriveLoading = false;
        }
    }

    private async void LcdOverdrive_Toggled(object sender, RoutedEventArgs e)
    {
        if (_overdriveLoading || _overdriveBusy || !_overdriveAvailable) return;

        var wanted = TogLcdOverdrive.IsChecked == true;
        _overdriveBusy = true;
        TogLcdOverdrive.IsEnabled = false;

        try
        {
            if (!await Task.Run(() => AcerWmiManager.SetLcdOverdrive(wanted)))
            {
                Logger.Warn("LCD overdrive: the firmware refused the change.");
                SetOverdriveToggle(!wanted);
                return;
            }

            // The firmware can lag a write; one early read would look like a refusal.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(120);
                var applied = await Task.Run(() => AcerWmiManager.GetLcdOverdrive());

                if (applied is { Supported: true, On: var on } && on == wanted)
                    return;

                if (applied is null)
                    continue;

                if (attempt == 2)
                {
                    Logger.Warn($"LCD overdrive: wrote {wanted}, firmware reports " +
                                $"supported={applied.Value.Supported}, on={applied.Value.On}.");
                    SettingsManager.Save("LcdOverdriveRefused", 1);
                    _overdriveAvailable = false;
                    SetOverdriveToggle(false);
                    LcdOverdriveRow.Visibility = Visibility.Collapsed;
                }
            }

            // Every read came back empty: never leave the toggle claiming a state the
            // firmware never confirmed.
            if (_overdriveAvailable) SetOverdriveToggle(!wanted);
        }
        catch (Exception ex)
        {
            Logger.Warn("LCD overdrive: could not apply the change.", ex);
            SetOverdriveToggle(!wanted);
        }
        finally
        {
            _overdriveBusy = false;
            TogLcdOverdrive.IsEnabled = _overdriveAvailable;
        }
    }

    private void SetOverdriveToggle(bool on)
    {
        _overdriveLoading = true;
        try
        {
            TogLcdOverdrive.IsChecked = on;
        }
        finally
        {
            _overdriveLoading = false;
        }
    }

    // --- sound --------------------------------------------------------------------------------

    private void SoundPreset_Changed(object sender, SelectionChangedEventArgs e) =>
        _sound.OnPresetChanged();

    private void CoolBoost_Toggled(object sender, RoutedEventArgs e)
    {
        if (_coolBoostLoading) return;
        if (CoolBoostCard.Visibility != Visibility.Visible) return;

        var on = TogCoolBoost.IsChecked == true;
        if (AcerWmiManager.SetCoolBoost(on))
        {
            _coolBoostOn = on;
        }
        else
        {
            Logger.Warn($"CoolBoost: the firmware refused to turn it {(on ? "on" : "off")}.");
            RefreshCoolBoost();
        }

        // The card's row is the visible state, so it is re-read rather than assumed.
        RefreshDashStatus();
    }

    // --- fan ----------------------------------------------------------------------------------

    private FanCurveWindow? _activeCurveWindow;

    private void OpenCurveEditor_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;

        if (_activeCurveWindow is { IsLoaded: true })
        {
            _activeCurveWindow.Activate();
            return;
        }

        _activeCurveWindow = new FanCurveWindow(vm)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        _activeCurveWindow.Closed += (_, _) =>
        {
            _activeCurveWindow = null;
            RefreshDashStatus();
        };
        _activeCurveWindow.Show();
    }

    // --- page host ----------------------------------------------------------------------------

    /// <summary>Built on first use, then kept: the page's timer and state survive navigation.</summary>
    private SiliconPage Silicon => _silicon ??= Add(new SiliconPage());
    private LightPage Lighting => _light ??= Add(new LightPage());
    private SetupPage Setup => _setup ??= Add(new SetupPage());
    private ScenesPage Scenes => _scenes ??= Add(new ScenesPage());

    private T Add<T>(T page) where T : UIElement
    {
        PageHost.Children.Add(page);
        return page;
    }

    // --- window settings (SETUP > Theme drives these) -----------------------------------------

    /// <summary>
    /// Hidden only takes the bar away: the wheel, the keyboard and touch panning still scroll the
    /// page. Pages that are not built yet read the saved value when they are.
    /// </summary>
    internal void ApplyScrollbars(bool show)
    {
        var mode = show ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;

        DashPage.VerticalScrollBarVisibility = mode;
        _silicon?.SetScrollbars(mode);
        _light?.SetScrollbars(mode);
        _scenes?.SetScrollbars(mode);
        _setup?.SetScrollbars(mode);
    }

    /// <summary>
    /// The UI scale multiplies the whole surface; the window layout is divided by it. 100% is the
    /// density the desktop layout is drawn at, which is 1.25x the raw measure, so the numbers on
    /// the combo mean what they mean on the compact card.
    /// </summary>
    internal const double DesktopScaleBase = 1.25;

    internal void ApplyDesktopScale(int percent)
    {
        var scale = Math.Clamp(percent, 50, 200) / 100.0 * DesktopScaleBase;
        Root.LayoutTransform = new ScaleTransform(scale, scale);
    }

    internal void ApplyWindowOpacity(int percent)
    {
        _opacity = Math.Clamp(percent, 90, 100);
        _activeCurveWindow?.ApplyWindowOpacity(_opacity);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || _fadeInPending) return;

        if (_windowFade.IsActive && !_closeFadeActive)
        {
            _windowFade.Cancel();
            SetDwmTransitionsSuppressed(hwnd, false);
        }

        try
        {
            SetWindowOpacity(hwnd, _opacity);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Logger.Warn("Dashboard: window opacity is unavailable.", ex);
        }
    }

    private static void SetLayeredAlpha(IntPtr hwnd, byte alpha)
    {
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLong(hwnd, GwlExStyle);
        if (style == 0 && Marshal.GetLastWin32Error() != 0) return;

        if ((style & WsExLayered) == 0)
        {
            if (!SetWindowSubclass(hwnd, OpacitySubclass, UIntPtr.Zero, UIntPtr.Zero))
                return;

            if (SetWindowLong(hwnd, GwlExStyle, style | WsExLayered) == 0 && Marshal.GetLastWin32Error() != 0)
            {
                RemoveWindowSubclass(hwnd, OpacitySubclass, UIntPtr.Zero);
                return;
            }
        }

        SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
    }

    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;
    private const uint WmStyleChanging = 0x007C;
    private const uint WmNcDestroy = 0x0082;
    private const uint RdwInvalidateFrame = 0x0401;

    private delegate IntPtr WindowSubclassProc(
        IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    private static readonly WindowSubclassProc OpacitySubclass = OpacityWindowMessage;

    private static void SetWindowOpacity(IntPtr hwnd, int percent)
    {
        var style = GetWindowLong(hwnd, GwlExStyle);
        if (style == 0 && Marshal.GetLastWin32Error() != 0) return;

        var layered = (style & WsExLayered) != 0;
        if (percent == 100)
        {
            if (layered) ClearWindowOpacity(hwnd, style);
            return;
        }

        if (!layered)
        {
            if (!SetWindowSubclass(hwnd, OpacitySubclass, UIntPtr.Zero, UIntPtr.Zero))
            {
                Logger.Warn("Dashboard: could not install the window opacity subclass.");
                return;
            }

            if (SetWindowLong(hwnd, GwlExStyle, style | WsExLayered) == 0 && Marshal.GetLastWin32Error() != 0)
            {
                RemoveWindowSubclass(hwnd, OpacitySubclass, UIntPtr.Zero);
                Logger.Warn("Dashboard: could not enable the layered window style.");
                return;
            }
        }

        var alpha = (byte)Math.Round(percent * 255 / 100.0);
        if (SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha)) return;

        var error = Marshal.GetLastWin32Error();
        ClearWindowOpacity(hwnd, style);
        Logger.Warn($"Dashboard: could not set window opacity (error {error}).");
    }

    private static void ClearWindowOpacity(IntPtr hwnd, int style)
    {
        RemoveWindowSubclass(hwnd, OpacitySubclass, UIntPtr.Zero);
        SetWindowLong(hwnd, GwlExStyle, style & ~WsExLayered);
        RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RdwInvalidateFrame);
    }

    private static IntPtr OpacityWindowMessage(
        IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (message == WmNcDestroy) RemoveWindowSubclass(hwnd, OpacitySubclass, id);

        var result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (message == WmStyleChanging && unchecked((int)wParam.ToInt64()) == GwlExStyle)
        {
            // WPF clears WS_EX_LAYERED when AllowsTransparency is off. Preserve it after WPF
            // processes this message so Windows can blend the whole HWND without per-pixel alpha.
            var styleNew = Marshal.ReadInt32(lParam, sizeof(int));
            Marshal.WriteInt32(lParam, sizeof(int), styleNew | WsExLayered);
        }

        return result;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hwnd, IntPtr updateRect, IntPtr updateRegion, uint flags);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, WindowSubclassProc callback, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, WindowSubclassProc callback, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    internal void ApplyCardVisibility()
    {
        if (TemperatureCard is null) return;

        var showTemperature = SettingsProfile.Get("ShowTemperatureCard", 1) == 1;
        var showFans = SettingsProfile.Get("ShowFansCard", 1) == 1;
        var showDisplay = SettingsProfile.Get("ShowDisplayCard", 1) == 1;

        TemperatureCard.Visibility = showTemperature ? Visibility.Visible : Visibility.Collapsed;
        PowerSection.Visibility = SettingsProfile.Get("ShowPowerCard", 1) == 1 ? Visibility.Visible : Visibility.Collapsed;
        DisplayCard.Visibility = showDisplay ? Visibility.Visible : Visibility.Collapsed;
        FanSection.Visibility = showFans ? Visibility.Visible : Visibility.Collapsed;

        // A collapsed card in a star column leaves its share blank; collapse the column (and
        // the spacer next to it) to 0 so the visible cards expand into the space.
        if (RowAColTemperature is not null)
        {
            RowAColTemperature.Width = showTemperature ? new GridLength(8, GridUnitType.Star) : new GridLength(0);
            RowAColFans.Width = showFans ? new GridLength(4, GridUnitType.Star) : new GridLength(0);
            RowASpacer.Width = showTemperature && showFans ? new GridLength(10) : new GridLength(0);
        }

        if (RowBColDisplay is not null)
        {
            RowBColDisplay.Width = showDisplay ? new GridLength(4, GridUnitType.Star) : new GridLength(0);
            RowBSpacer2.Width = showDisplay ? new GridLength(10) : new GridLength(0);
        }
    }

    internal static bool ShouldRestoreMaximized(
        System.Windows.WindowState state, bool wasMaximized, bool fromMinimized, long msSinceRestore) =>
        state == System.Windows.WindowState.Normal && wasMaximized &&
        (fromMinimized || msSinceRestore is >= 0 and <= RestoreMaximizedGuardMs);

    /// <summary>Normal-window size to show: live bounds when Normal, restore bounds when maximised, else saved.</summary>
    internal static (int Width, int Height) ResolveNormalSize(
        bool isNormal, double width, double height, double restoreWidth, double restoreHeight, int savedWidth, int savedHeight)
    {
        if (isNormal && width >= 100 && height >= 100)
            return ((int)Math.Round(width), (int)Math.Round(height));
        if (restoreWidth >= 100 && restoreHeight >= 100)
            return ((int)Math.Round(restoreWidth), (int)Math.Round(restoreHeight));
        return (savedWidth, savedHeight);
    }

    internal (int Width, int Height) LiveNormalSize() => ResolveNormalSize(
        WindowState == WindowState.Normal, Width, Height,
        RestoreBounds.Width, RestoreBounds.Height,
        SettingsManager.Get("DesktopWidth", 1280), SettingsManager.Get("DesktopHeight", 820));

    internal void ResetWindowSize()
    {
        SettingsManager.Save("DesktopWidth", 1280);
        SettingsManager.Save("DesktopHeight", 820);
        SettingsManager.Save("DesktopMaximized", 1);

        WindowState = WindowState.Normal;
        Width = 1280;
        Height = 820;
        WindowState = WindowState.Maximized;
    }

    /// <summary>The compact card and this window are separate processes, so one hands over.</summary>
    internal void SwitchDashboardMode(bool desktop)
    {
        DashboardModes.Set(desktop);
        DashboardModes.Open(desktop);
        Close();
    }

    /// <summary>A theme change replaces the brushes the power pill was drawn with.</summary>
    internal void InvalidateDashPill() => _pillOnline = null;



    private void TemperaturePlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetThermalChartSize(e.NewSize.Width, e.NewSize.Height);

    private void TemperaturePlot_MouseMove(object sender, MouseEventArgs e)
    {
        _temperatureHoverX = e.GetPosition(TemperaturePlot).X;
        TemperatureSmoothPlot.IsHoverActive = true;
        RefreshTemperatureHover(forceText: true);
    }

    private void TemperaturePlot_MouseLeave(object sender, MouseEventArgs e) => ClearTemperatureHover();

    private void RefreshTemperatureHover(bool forceText)
    {
        if (Vm is null || double.IsNaN(_temperatureHoverX) ||
            !TemperatureSmoothPlot.TryEvaluateHover(_temperatureHoverX, forceText, out var eval))
        {
            TemperatureHoverLine.Visibility = Visibility.Collapsed;
            TemperatureHoverCpuDot.Visibility = Visibility.Collapsed;
            TemperatureHoverGpuDot.Visibility = Visibility.Collapsed;
            TemperatureHoverChip.Visibility = Visibility.Collapsed;
            return;
        }

        TemperatureHoverLine.X1 = eval.ColumnX;
        TemperatureHoverLine.X2 = eval.ColumnX;
        TemperatureHoverLine.Visibility = Visibility.Visible;

        if (eval.Primary.HasValue)
        {
            Canvas.SetLeft(TemperatureHoverCpuDot, eval.ColumnX - 3.5);
            Canvas.SetTop(TemperatureHoverCpuDot, eval.Primary.ScreenY - 3.0);
        }
        TemperatureHoverCpuDot.Visibility = eval.Primary.HasValue ? Visibility.Visible : Visibility.Collapsed;

        if (eval.Secondary.HasValue)
        {
            Canvas.SetLeft(TemperatureHoverGpuDot, eval.ColumnX - 3.5);
            Canvas.SetTop(TemperatureHoverGpuDot, eval.Secondary.ScreenY - 3.0);
        }
        TemperatureHoverGpuDot.Visibility = eval.Secondary.HasValue ? Visibility.Visible : Visibility.Collapsed;

        if (!eval.RefreshText && TemperatureHoverChip.Visibility == Visibility.Visible)
            return;

        var seconds = Math.Max(0, (int)Math.Round(eval.AgeSeconds));
        var when = seconds < 60
            ? Loc.F("-{0} s", seconds)
            : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);

        var text = eval.Primary.HasValue
            ? Loc.F("{0} \u00b7 CPU {1}", when, TemperatureDisplay.Short((int)Math.Round(eval.Primary.Value)))
            : when;
        if (eval.Secondary.HasValue)
            text += Loc.F(" \u00b7 GPU {0}", TemperatureDisplay.Short((int)Math.Round(eval.Secondary.Value)));

        TemperatureHoverText.Text = text;
        TemperatureHoverChip.Visibility = Visibility.Visible;

        TemperatureHoverChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = TemperatureHoverChip.DesiredSize;
        var width = TemperaturePlot.ActualWidth > 0 ? TemperaturePlot.ActualWidth : 720;
        var left = eval.ColumnX < width / 2 ? width - size.Width - 2 : 2;

        Canvas.SetLeft(TemperatureHoverChip, Math.Max(0, left));
        Canvas.SetTop(TemperatureHoverChip, 0);
    }

    private void ClearTemperatureHover()
    {
        _temperatureHoverX = double.NaN;
        TemperatureSmoothPlot.IsHoverActive = false;
        TemperatureSmoothPlot.ResetHoverThrottle();
        TemperatureHoverLine.Visibility = Visibility.Collapsed;
        TemperatureHoverCpuDot.Visibility = Visibility.Collapsed;
        TemperatureHoverGpuDot.Visibility = Visibility.Collapsed;
        TemperatureHoverChip.Visibility = Visibility.Collapsed;
    }
}
