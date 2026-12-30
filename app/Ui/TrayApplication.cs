using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Hooks;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

namespace Nitrous.Ui;

public sealed class TrayApplication : ApplicationContext
{
    private readonly NotifyIcon trayIcon;
    private readonly NotifyIcon gpuTrayIcon;
    private readonly NitroKeyHook _nitroHook;
    private readonly NvidiaGpuManager _gpuManager = new();
    private bool? _wasOnAcPower;
    private int _powerEventId;
    private int _resumeInFlight;
    private int _resumeEventId;
    private int _reassertGeneration;
    private int _displayEventId;
    private readonly SemaphoreSlim _powerGate = new(1, 1);

    private readonly CancellationTokenSource _engineCts = new();
    private readonly object _telemetryHistoryGate = new();
    private TelemetryHistoryCollector? _telemetryHistory;
    private bool _telemetryHistoryStartFailureLogged;
    private int _lastAppliedCpuSpeed = -1;
    private int _lastAppliedGpuSpeed = -1;
    private readonly FanRampState _cpuRamp = new();
    private readonly FanRampState _gpuRamp = new();
    private readonly TempSmoother _cpuTempSmoother = new();
    private readonly TempSmoother _gpuTempSmoother = new();
    private readonly SemaphoreSlim _fanEngineWake = new(0, 1);
    private int _curveReloadRequested;

    /// <summary>The fan engine's period; also the step the ramp-down rate is measured against.</summary>
    private static readonly TimeSpan FanEngineTick = TimeSpan.FromSeconds(2);

    /// <summary>Forgets the ramp, smoother and applied speeds, so the next tick starts from the curve.</summary>
    private void ResetFanRamp()
    {
        _lastAppliedCpuSpeed = _lastAppliedGpuSpeed = -1;
        _cpuRamp.Reset();
        _gpuRamp.Reset();
        _cpuTempSmoother.Reset();
        _gpuTempSmoother.Reset();
    }
    private DateTime _lastOcWatchdogLog = DateTime.MinValue;

    private readonly GlobalHotkeyManager _hotkeys = new();
    private readonly EventWaitHandle _hotkeyChanged = HotkeyChangeSignal.CreateReceiver();
    private readonly EventWaitHandle _showDashboard = ShowDashboardSignal.CreateReceiver();
    private readonly EventWaitHandle _appearanceChanged = AppearanceChangeSignal.CreateReceiver();
    private readonly EventWaitHandle _fanCurveChanged = FanCurveChangeSignal.CreateReceiver();

    /// <summary>The keep-awake value this tray has applied; the engine tick watches for a change.</summary>
    private bool _keepAwakeWanted;
    private readonly Control _uiInvoker = new();

    // Serializes dashboard launches. A newly spawned dashboard needs a moment to create its
    // window, so repeated hotkey presses must not be mistaken for "no dashboard is running".
    private readonly object _dashboardGate = new();
    private Process? _dashboardProcess;
    private DateTime _dashboardLaunchUtc = DateTime.MinValue;
    private static readonly TimeSpan DashboardLaunchCooldown = TimeSpan.FromSeconds(2);

    // Created on demand and pre-warmed in the background. Building it eagerly costs GDI+
    // surfaces and a window handle in every tray session, including sessions that never
    // press the profile hotkey.
    private OsdForm? _osd;
    private HardwareOverlayForm? _monitorOverlay;
    private readonly object _overlayGate = new();
    private readonly SemaphoreSlim _overlaySampleGate = new(1, 1);
    private CancellationTokenSource? _overlayCts;
    private readonly OverlayTelemetrySampler _overlaySampler = new();
    private int _overlayIntervalMs;
    private MonitorMetric _lastOverlayMetrics;
    private MonitorOverlayConfig _overlayConfig;
    private bool _hasOverlayConfig;
    private bool _overlayDeepGpu = true;
    private OverlayTelemetrySnapshot _lastOverlaySnapshot;
    private bool _hasOverlaySnapshot;
    private ToolStripMenuItem? _overlayMenuItem;
    private ToolStripMenuItem? _powerModeMenuItem;
    private ToolStripMenuItem? _scenesMenuItem;

    private readonly Icon _appIcon;
    private Icon? _generatedIcon;
    private Icon? _generatedGpuIcon;
    private string _trayIconKey = "";
    private string _gpuTrayIconKey = "";
    private int _recentCpuTemp;
    private long _recentCpuTempTick;
    private const long TrayCpuTempCacheMs = 3000;

    // App profiles: the rule currently owning the mode and fans, and what to restore afterwards.
    private volatile int _appRuleProfileValue = -1;
    private volatile bool _appRuleOwned;
    private bool _appManualOverride;
    private bool _appProfileApplying;
    private bool _appStartupSweepDone;
    private PowerProfile _appRestoreProfile = PowerProfile.Performance;
    private PowerProfile _appAppliedProfile = PowerProfile.Performance;
    private int _appRuleIndex = -1;
    private string _appActiveName = "";

    private volatile int _appFanModeValue = -1; // (int)FanProfile, or no fan ownership
    private volatile bool _appFanOwned;
    private bool _appManualFanOverride;
    private bool _appFanApplying;
    private FanProfile _appRestoreFan = FanProfile.Auto;
    private FanProfile _appAppliedFan = FanProfile.Auto;

    private volatile bool _appAudioOwned;
    private bool _appManualAudioOverride;
    private bool _appAudioApplying;
    private string _appRestoreAudio = "";
    private string _appAppliedAudio = "";

    /// <summary>The processor boost before a scene rule took it, -1 when there is nothing to restore.</summary>
    private int _appRestoreBoost = -1;

    /// <summary>The CoolBoost state before a scene rule took it; null when the scene did not set it.</summary>
    private bool? _appRestoreCoolBoost;

    /// <summary>The boost a rule last applied, -1 when none; a manual change is compared with it.</summary>
    private int _appAppliedBoost = -1;

    /// <summary>The CoolBoost value a rule last applied, null when it did not set one.</summary>
    private bool? _appAppliedCoolBoost;

    // Microphone level guard: Core Audio notifications for the endpoints, the coalescing flag for a
    // burst of them, and the last correction per device (a repeated fight logs once a minute).
    private MicrophoneWatcher? _microphoneWatcher;
    private BatteryPowerWatcher? _batteryWatcher;
    private int _micReconcilePending;
    private readonly Dictionary<string, (double From, DateTime At)> _micRestoreLog = new();
    private readonly object _micLogGate = new();

    private readonly EventWaitHandle _appProfileChanged = AppProfileChangeSignal.CreateReceiver();
    private readonly SemaphoreSlim _appProfileGate = new(1, 1);
    private ProcessEventWatcher? _processWatcher;
    private HashSet<string> _appWatchNames = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _appWatchExecutables = new(StringComparer.OrdinalIgnoreCase);
    private bool _appProfilePollingStarted;

    private volatile bool _shuttingDown;
    private int _cleanupStarted;
    private string _registeredCycleHotkey = "";
    private string _registeredDashboardHotkey = "";

    // The updater may call back from a worker thread; marshal cleanup/exit to the tray thread.
    private void ExitFromAnyThread()
    {
        if (_shuttingDown) return;

        try
        {
            if (_uiInvoker.IsDisposed) return;

            if (_uiInvoker.InvokeRequired)
                _uiInvoker.BeginInvoke((Action)(() => ExitCore(killUiProcesses: false)));
            else
                ExitCore(killUiProcesses: false);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private const int HK_CYCLE_POWER = 1;
    private const int HK_CYCLE_FAN = 2;
    private const int HK_SCREEN_SYNC = 3;
    private const int HK_SOUND_SYNC = 4;
    private const int HK_NEXT_EFFECT = 5;
    private const int HK_NVIDIA_APP = 6;
    private const int HK_APP_PROFILES = 7;
    private const int HK_MUTE_MIC = 8;
    private const int HK_TOGGLE_OVERLAY = 9;
    private const int HK_CYCLE_SCENE = 10;
    private const int HK_DASHBOARD = 99;

    private static readonly (string Name, KeyboardEffect Effect)[] GlobalEffectCycle =
    {
        ("Static", KeyboardEffect.Static),
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon),
        ("Wave", KeyboardEffect.Wave),
        ("Ripple", KeyboardEffect.Shifting),
        ("Zoom", KeyboardEffect.Zoom),
        ("Snake", KeyboardEffect.Meteor),
        ("Disco", KeyboardEffect.Twinkling)
    };

    private static readonly (string Name, KeyboardEffect Effect)[] DynamicEffectCycle =
    {
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon),
        ("Wave", KeyboardEffect.Wave),
        ("Ripple", KeyboardEffect.Shifting),
        ("Zoom", KeyboardEffect.Zoom),
        ("Snake", KeyboardEffect.Meteor),
        ("Disco", KeyboardEffect.Twinkling)
    };

    /// <summary>Whether the keyboard has RGB zones, which screen sync and effects need.</summary>
    private static bool LightingZoned() =>
        KeyboardLighting.IsAvailable() &&
        AcerCapabilitiesProvider.Current.Smbios.KeyboardColor is not 1;

    /// <summary>Whether sound sync has a path: RGB zones or a backlight with all five steps.</summary>
    private static bool SoundSyncAvailable()
    {
        if (LightingZoned()) return true;

        var path = AcerWmiManager.GetKeyboardBacklightPath();
        if (path == AcerWmiManager.KeyboardBacklightPath.None) return false;

        // A WMI backlight with fewer than five steps has no control to pulse: the Fn key covers them.
        AcerWmiManager.LoadKeyboardBrightnessLevels();
        return path != AcerWmiManager.KeyboardBacklightPath.Wmi
            || !AcerWmiManager.KeyboardBrightnessStepsReduced;
    }

    private static bool SyncOn()
    {
        var value = SettingsManager.Get("KbSyncEnabled", -1);
        return value >= 0 ? value == 1 : SettingsManager.Get("KbScreenSync", 0) == 1;
    }

    public TrayApplication()
    {
        // Logger is initialized once in Program.Main, which also records the tray/dashboard role.

        // Force creation of the marshaling handle on the tray/UI thread.
        _ = _uiInvoker.Handle;

        _appIcon = SystemIcons.Shield;
        try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Shield; } catch { }

        trayIcon = new NotifyIcon { Icon = _appIcon, Visible = true, Text = "Nitrous" };
        trayIcon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(); };
        gpuTrayIcon = new NotifyIcon { Icon = _appIcon, Visible = false, Text = "Nitrous" };
        gpuTrayIcon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(); };

        BuildContextMenu();
        RefreshTrayIcon();

        if (string.Equals(UiPreferences.TrayIconStyle, "temperature", StringComparison.Ordinal))
        {
            _ = Task.Run(() =>
            {
                if (_shuttingDown) return;
                var (cpuTemp, gpuTemp) = ReadTrayTemperaturesOffUi();
                if ((cpuTemp > 0 || gpuTemp > 0) && !_shuttingDown)
                    RunOnUi(() => RefreshTrayIcon(cpuTemp, gpuTemp));
            });
        }

        SystemEvents.PowerModeChanged += OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _ = Task.Run(() => UpdateManager.CheckForUpdatesAsync(true, ExitFromAnyThread));

        // Test builds and a moved exe leave the startup task on an old path. Fix it silently: the
        // task existing is the user's "run on startup is on".
        _ = Task.Run(() => StartupManager.EnsureStartupPath(Application.ExecutablePath));

        _nitroHook = new NitroKeyHook();
        _nitroHook.NitroKeyPressed += (s, e) => _uiInvoker.BeginInvoke((Action)ShowDashboard);

        // The power-mode key on models that send it over the Acer gaming collection instead of a
        // firmware event (the AN16S-61 does; measured). NitroSense applies the same key itself, so
        // this only steps the mode when it is not running.
        _nitroHook.ModeKeyPressed += OnHidModeKeyPressed;

        // The physical Mode key, on the models whose firmware raises an event for it and applies
        // nothing itself. It walks the same cycle as Nitrous' own hotkey.
        FirmwareEvents.ModeKeyPressed += OnModeKeyPressed;
        _nitroHook.WindowsKeyLockPressed += OnWindowsKeyLockPressed;
        FirmwareEvents.TouchpadChanged += OnTouchpadChanged;
        _overlaySampler.StartFrameSession();
        FirmwareEvents.Start();

        _batteryWatcher = new BatteryPowerWatcher();
        _batteryWatcher.BatteryChanged += OnBatteryPowerChanged;

        _hotkeys.HotkeyPressed += OnCustomHotkeyPressed;
        ReloadHotkeys();

        _ = Task.Run(async () =>
        {
            // A flat 8 s existed because a login-time apply did not stick while the firmware was
            // still settling (12 Sep, "power and fan profile isn't synced by power state on boot").
            // Keep that margin only when this start is within a few minutes of boot; a manual launch
            // gets the shorter wait.
            var justBooted = TimeSpan.FromMilliseconds(Environment.TickCount64) < TimeSpan.FromMinutes(3);
            await Task.Delay(justBooted ? 8000 : 3000);
            if (_shuttingDown) return;

            CpuPowerCap.MigrateLegacyCap(GetActivePowerProfile(
                SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online));
            await ApplyPowerSettingsAsync(isStartup: true, force: true);
            try { await ChargeOnce.EvaluateAsync(); } catch (Exception ex) { Logger.Warn("Battery charge once: startup evaluation failed.", ex); }
            _startupApplyDone = true;
            _ = ReassertSavedModeAsync(justBooted);
            if (_shuttingDown) return;

            if (!GpuPowerState.IsAsleep)
                await _gpuManager.ApplyOnBootAsync(NvidiaGpuManager.TuningProfile());
            else
                Logger.Info("GPU OC: startup: the dGPU is asleep; offsets will apply when it wakes.");

            // Build the overlay cards while the machine is idle. This keeps the first hotkey
            // instant without holding GDI+ surfaces for users who never switch profiles.
            if (_shuttingDown) return;

            // The OSD is also raised by system events (Fn + Win, the touchpad hotkey), so the
            // window and those status cards are built even without an action hotkey.
            RunOnUi(() =>
            {
                var osd = EnsureOsd();
                if (osd is null) return;
                if (AnyOsdHotkey()) osd.Prewarm();
                osd.PrewarmStatus(Color.FromArgb(255, 69, 58), Loc.T("WINDOWS KEY"), Loc.T("LOCKED"));
                osd.PrewarmStatus(Color.FromArgb(167, 139, 250), Loc.T("WINDOWS KEY"), Loc.T("UNLOCKED"));
                osd.PrewarmStatus(Color.FromArgb(255, 69, 58), Loc.T("TOUCHPAD"), Loc.T("DISABLED"));
                osd.PrewarmStatus(Color.FromArgb(167, 139, 250), Loc.T("TOUCHPAD"), Loc.T("ENABLED"));
            });
        });

        // Apply the saved lighting preset once at startup. The dashboard no longer writes it on
        // open, so a brightness change made with the Fn keys is not undone just by showing the
        // window. Sync-enabled sessions are left to the worker.
        _ = Task.Run(() =>
        {
            try
            {
                if (SettingsManager.Get("KbSyncEnabled", -1) != 1)
                {
                    LightingSync.ReapplySavedPreset();
                    LightingSync.ApplySavedBacklightAtStartup();
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Lighting: startup restore failed.", ex);
            }
        });

        // A thread execution-state flag, so it is set on this thread: the tray outlives every dashboard.
        _keepAwakeWanted = SettingsManager.Get("KeepAwake", 0) == 1;
        KeepAwake.Apply(_keepAwakeWanted);

        StartBackgroundEngine();
    }

    private void BuildContextMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
        menu.Items.Add(Loc.T("Open Nitrous"), null, (s, e) => ShowDashboard());
        if (NvidiaTools.Find() is { } vendorTool)
            menu.Items.Add(Loc.F("Open {0}", vendorTool.Label), null, (s, e) => NvidiaTools.Open());
        _overlayMenuItem = new ToolStripMenuItem(Loc.T("Hardware Overlay"), null, (s, e) => ToggleMonitorOverlayFromTray());
        menu.Items.Add(_overlayMenuItem);
        _powerModeMenuItem = new ToolStripMenuItem(Loc.T("Power Mode"));
        menu.Items.Add(_powerModeMenuItem);
        _scenesMenuItem = new ToolStripMenuItem(Loc.T("Scenes"));
        menu.Items.Add(_scenesMenuItem);
        menu.Opening += (s, e) =>
        {
            if (_overlayMenuItem is not null)
                _overlayMenuItem.Checked = MonitorOverlayPreferences.Enabled;

            RebuildPowerModeMenu();
            RebuildScenesMenu();
        };
        menu.Items.Add(Loc.T("Reset Dashboard Position"), null, (s, e) => ResetDashboardPosition());
        menu.Items.Add(Loc.T("Check for Updates..."), null, async (s, e) => await UpdateManager.CheckForUpdatesAsync(false, ExitFromAnyThread));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Loc.T("Restart"), null, Restart);
        menu.Items.Add(Loc.T("Exit"), null, Exit);
        trayIcon.ContextMenuStrip = menu;
    }

    private void RebuildPowerModeMenu()
    {
        if (_powerModeMenuItem is null) return;

        _powerModeMenuItem.DropDownItems.Clear();
        var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        var active = GetActivePowerProfile(isOnline);
        foreach (var mode in AcerWmiManager.AllowedProfileChoices(isOnline))
        {
            var target = mode;
            var item = new ToolStripMenuItem(Loc.T(target.ToString())) { Checked = target == active };
            item.Click += async (s, e) =>
            {
                try { await ApplyPowerModeAsync(target); }
                catch (Exception ex) { Logger.Warn($"Power: the tray menu could not apply {target}.", ex); }
            };
            _powerModeMenuItem.DropDownItems.Add(item);
        }
    }

    private void RebuildScenesMenu()
    {
        if (_scenesMenuItem is null) return;

        _scenesMenuItem.DropDownItems.Clear();
        var scenes = SceneStore.Load();
        var active = SceneStore.ActiveId;
        foreach (var scene in scenes)
        {
            var id = scene.Id;
            _scenesMenuItem.DropDownItems.Add(
                new ToolStripMenuItem(scene.Name, null, (s, e) => SceneStore.SetActive(id))
                {
                    Checked = id == active
                });
        }

        _scenesMenuItem.Enabled = scenes.Count > 0;
    }

    private void RecordCpuTemp(int temp)
    {
        if (temp <= 0) return;
        Volatile.Write(ref _recentCpuTemp, temp);
        Volatile.Write(ref _recentCpuTempTick, Environment.TickCount64);
    }

    private int ReadCachedCpuTemp(long maxAgeMs = TrayCpuTempCacheMs)
    {
        var cached = Volatile.Read(ref _recentCpuTemp);
        if (cached <= 0) return 0;

        var age = Environment.TickCount64 - Volatile.Read(ref _recentCpuTempTick);
        return age >= 0 && age <= maxAgeMs ? cached : 0;
    }

    private (int CpuTemp, int GpuTemp) ReadTrayTemperaturesOffUi()
    {
        if (!string.Equals(UiPreferences.TrayIconStyle, "temperature", StringComparison.Ordinal))
            return (0, 0);

        // Leave a margin so the tray's own previous sample is not treated as fresh.
        var cacheMs = Math.Min(TrayCpuTempCacheMs, Math.Max(0, UiPreferences.TrayRefreshSeconds * 1000L - 500));

        var cpuTemp = ReadCachedCpuTemp(cacheMs);
        if (cpuTemp <= 0)
        {
            cpuTemp = AcerWmiManager.GetCpuTemperature();
            RecordCpuTemp(cpuTemp);
        }

        var gpuTemp = 0;
        if (!GpuPowerState.IsAsleep)
        {
            gpuTemp = AcerWmiManager.GetGpuTemperature();
        }

        return (cpuTemp, gpuTemp);
    }

    /// <summary>
    /// Rebuilds the tray icon from the Theme choice: the app logo, the active mode's initial, or
    /// the CPU and GPU temperatures. The dashboard writes the preference; this reads it on a slow timer.
    /// Temperature reads are supplied from a background thread so the WinForms UI thread never
    /// blocks on WMI.
    /// </summary>
    private void RefreshTrayIcon(int? cpuTemp = null, int? gpuTemp = null)
    {
        if (_shuttingDown || trayIcon == null) return;

        var style = UiPreferences.TrayIconStyle;
        var profile = GetActivePowerProfile(
            SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);

        var icon = _appIcon;
        var key = "logo";
        var tooltip = "Nitrous";

        if (string.Equals(style, "nitrous-mono", StringComparison.Ordinal) ||
            string.Equals(style, "nitro-mono", StringComparison.Ordinal))
        {
            var ink = ThemeManager.ResolveTrayInk();
            key = $"mono|{style}|{ink.ToArgb()}";
            tooltip = "Nitrous";
            if (!string.Equals(key, _trayIconKey, StringComparison.Ordinal))
            {
                var resource = string.Equals(style, "nitrous-mono", StringComparison.Ordinal)
                    ? TrayIconRenderer.NitrousMarkResource
                    : TrayIconRenderer.NitroMarkResource;
                icon = TrayIconRenderer.CreateMonochrome(resource, ink) ?? _appIcon;
            }
        }
        else if (string.Equals(style, "mode", StringComparison.Ordinal))
        {
            var fill = ModeColors.For(profile);
            key = $"mode|{profile}|{fill.ToArgb()}";
            tooltip = Loc.F("Nitrous \u00b7 {0}", Loc.T(profile.ToString()));
            if (!string.Equals(key, _trayIconKey, StringComparison.Ordinal))
                icon = TrayIconRenderer.Create(profile.ToString()[..1], fill, ModeColors.InkFor(fill));
        }
        else if (string.Equals(style, "temperature", StringComparison.Ordinal))
        {
            var temperature = cpuTemp is > 0 ? cpuTemp.Value : ReadCachedCpuTemp();
            if (temperature > 0)
            {
                var accent = AccentColor();
                var ink = ModeColors.InkFor(accent);
                key = $"temperature|{TemperatureDisplay.Convert(temperature)}|{accent.ToArgb()}";
                tooltip = Loc.F("Nitrous \u00b7 CPU {0}", TemperatureDisplay.Short(temperature));
                if (!string.Equals(key, _trayIconKey, StringComparison.Ordinal))
                {
                    icon = TrayIconRenderer.Create(
                        $"{TemperatureDisplay.Convert(temperature)}", accent, ink, square: true);
                }
            }
            else
            {
                key = "temperature|none";
            }
        }

        // Rebuild only when the drawn content changes: at a steady temperature this skips the
        // bitmap, PNG and icon allocation on every refresh.
        if (!string.Equals(key, _trayIconKey, StringComparison.Ordinal))
        {
            _trayIconKey = key;

            // Assign before disposing: the old icon is still on screen until the new one is set.
            var previous = _generatedIcon;
            _generatedIcon = ReferenceEquals(icon, _appIcon) ? null : icon;
            trayIcon.Icon = icon;
            previous?.Dispose();
        }

        trayIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;

        var gpuTemperature = gpuTemp ?? 0;
        if (string.Equals(style, "temperature", StringComparison.Ordinal) && gpuTemperature > 0)
        {
            var gpuColor = ThemeManager.ResolveTrayGpuAccent();
            var gpuKey = $"gpu-temperature|{TemperatureDisplay.Convert(gpuTemperature)}|{gpuColor.ToArgb()}";
            if (!string.Equals(gpuKey, _gpuTrayIconKey, StringComparison.Ordinal))
            {
                _gpuTrayIconKey = gpuKey;
                var gpuIcon = TrayIconRenderer.Create(
                    $"{TemperatureDisplay.Convert(gpuTemperature)}", gpuColor,
                    ModeColors.InkFor(gpuColor), square: true);

                // Assign before disposing: the old icon is still on screen until the new one is set.
                var previousGpu = _generatedGpuIcon;
                _generatedGpuIcon = gpuIcon;
                gpuTrayIcon.Icon = gpuIcon;
                previousGpu?.Dispose();
            }

            var gpuTooltip = Loc.F("Nitrous \u00b7 GPU {0}", TemperatureDisplay.Short(gpuTemperature));
            gpuTrayIcon.Text = gpuTooltip.Length > 63 ? gpuTooltip[..63] : gpuTooltip;
            gpuTrayIcon.Visible = true;
        }
        else
        {
            gpuTrayIcon.Visible = false;
        }
    }

    private static Color AccentColor() => ThemeManager.ResolveTrayAccent();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private void ShowDashboard()
    {
        // The hotkey and the tray menu can fire in quick succession, and the dashboard takes a
        // few hundred milliseconds to create its window. Without this gate, each press during
        // that gap sees "no window" and spawns another dashboard process.
        lock (_dashboardGate)
        {
            var current = Process.GetCurrentProcess();
            var processName = current.ProcessName;
            var currentId = current.Id;
            current.Dispose();

            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var p in processes)
                {
                    if (p.Id == currentId) continue;

                    // Found the existing UI process. Restore and bring to front.
                    var hWnd = p.MainWindowHandle;
                    if (hWnd != IntPtr.Zero)
                    {
                        BringToForeground(hWnd);
                        return; // Prevent spawning a new instance
                    }
                }
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }

            // The dashboard is still starting, so its window does not exist yet. Ignore the
            // extra press instead of starting a second copy.
            if (_dashboardProcess != null)
            {
                if (!HasExited(_dashboardProcess))
                    return;

                _dashboardProcess.Dispose();
                _dashboardProcess = null;
            }

            // A very recent launch that did not produce a process (for example, the shell
            // handed the request to an existing instance) is also treated as a repeat.
            if (DateTime.UtcNow - _dashboardLaunchUtc < DashboardLaunchCooldown)
                return;

            try
            {
                var mode = DashboardModes.IsDesktop ? "--ui --desktop" : "--ui";
                _dashboardProcess = Process.Start(
                    new ProcessStartInfo(Application.ExecutablePath, mode) { UseShellExecute = true });
                _dashboardLaunchUtc = DateTime.UtcNow;

                // A process started from here does not inherit the keyboard focus - the Nitro key is
                // pressed while another app has it - so Windows leaves the new window behind. Wait for
                // it and put it in front the same way the tray icon does.
                if (_dashboardProcess is { } launched)
                    _ = Task.Run(() => WaitForWindowAndFocus(launched));
            }
            catch (Exception ex)
            {
                Logger.Warn("Dashboard: could not start the UI process.", ex);
                ExplainMissingExecutable();
            }
        }
    }

    private bool _missingExecutableNoticeShown;

    /// <summary>
    /// The tray outlives its own .exe when the download is replaced, moved or cleaned up while it runs.
    /// Every later dashboard launch then fails with "the system cannot find the file specified", and a
    /// fresh copy cannot start either because this instance holds the single-instance mutex - the user
    /// sees "Nitrous will not open" and has to kill it from Task Manager. Say what happened, and offer
    /// the way out.
    /// </summary>
    private void ExplainMissingExecutable()
    {
        if (_missingExecutableNoticeShown) return;
        _missingExecutableNoticeShown = true;

        var path = Application.ExecutablePath;
        var gone = !System.IO.File.Exists(path);

        Logger.Warn(gone
            ? $"Dashboard: '{path}' no longer exists; this instance cannot open its window."
            : "Dashboard: the UI process would not start; see the log for the exception.");

        var text = gone
            ? Loc.F("Nitrous is still running, but the file it was started from is gone:\n\n{0}\n\nThat happens when a download is replaced or removed while Nitrous keeps running. This copy can no longer open its window, and a new copy cannot start while this one runs.\n\nQuit Nitrous now, then start the new file?", path)
            : Loc.T("Nitrous could not open its window.\n\nQuit Nitrous and start it again?");

        var answer = MessageBox.Show(
            text, "Nitrous", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

        if (answer == DialogResult.Yes) ExitFromAnyThread();
    }

    /// <summary>
    /// Brings the dashboard window to the foreground even though this process did not receive the last
    /// input event (which is the case for the Nitro key and the second-launch signal). Windows refuses
    /// SetForegroundWindow in that situation, so the call borrows the foreground thread's input queue.
    /// SW_RESTORE is only used when the window is minimised: on a maximised window it would un-maximise.
    /// </summary>
    private static void BringToForeground(IntPtr handle)
    {
        const int SW_RESTORE = 9;

        if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);

        SetForegroundWindow(handle);
        if (GetForegroundWindow() == handle) return;

        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var currentThread = GetCurrentThreadId();

        var attached = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
                attached = AttachThreadInput(currentThread, foregroundThread, true);

            SetForegroundWindow(handle);
            BringWindowToTop(handle);
        }
        catch (Exception ex)
        {
            Logger.Warn("Dashboard: could not bring the window to the front.", ex);
        }
        finally
        {
            if (attached) AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    /// <summary>The window of a process started a moment ago does not exist yet; poll for it briefly.</summary>
    private static void WaitForWindowAndFocus(Process process)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (HasExited(process)) return;

            try
            {
                process.Refresh();

                var handle = process.MainWindowHandle;
                if (handle != IntPtr.Zero)
                {
                    BringToForeground(handle);
                    return;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Dashboard: could not inspect the new UI process.", ex);
                return;
            }

            Thread.Sleep(100);
        }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch { return true; }
    }

    /// <summary>
    /// Clears the saved dashboard position and, if the dashboard is already open (possibly on
    /// a monitor that was just removed), moves its window back to the primary work area.
    /// </summary>
    private void ResetDashboardPosition()
    {
        SettingsManager.Delete("WindowTop");
        SettingsManager.Delete("WindowLeft");

        var current = Process.GetCurrentProcess();
        var processName = current.ProcessName;
        var currentId = current.Id;
        current.Dispose();

        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);

        foreach (var process in Process.GetProcessesByName(processName))
        {
            try
            {
                if (process.Id == currentId) continue;

                var handle = process.MainWindowHandle;
                if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) continue;

                var width = Math.Max(1, rect.Right - rect.Left);
                var height = Math.Max(1, rect.Bottom - rect.Top);
                var x = workArea.Left + Math.Max(0, (workArea.Width - width) / 2);
                var y = workArea.Top + Math.Max(0, (workArea.Height - height) / 2);

                const int SW_RESTORE = 9;
                ShowWindow(handle, SW_RESTORE);
                SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0,
                    SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                SetForegroundWindow(handle);
            }
            catch (Exception ex)
            {
                Logger.Warn("Dashboard: could not reset the window position.", ex);
            }
            finally
            {
                process.Dispose();
            }
        }

        if (trayIcon.Visible)
            trayIcon.ShowBalloonTip(3000, "Nitrous", Loc.T("Dashboard position reset. It will open centered."), ToolTipIcon.Info);
    }

    private void ResetTelemetryHistorySamplers()
    {
        TelemetryHistoryCollector? collector;
        lock (_telemetryHistoryGate)
            collector = _telemetryHistory;
        try { collector?.ResetSamplers(); } catch { }
    }

    private void OnBatteryPowerChanged()
    {
        if (!ChargeOnce.IsActive) return;
        _ = Task.Run(async () =>
        {
            try { await ChargeOnce.EvaluateAsync(); }
            catch (Exception ex) { Logger.Warn("Battery charge once: evaluation failed.", ex); }
        });
    }

    private async void OnPowerStateChanged(object sender, PowerModeChangedEventArgs e)
    {
        try
        {
            if (e.Mode == PowerModes.StatusChange)
            {
                if (Volatile.Read(ref _resumeInFlight) != 0) return;
                var eventId = Interlocked.Increment(ref _powerEventId);
                // 3.5 s, not 1.5: an Advanced Optimus machine flips the display between the dGPU and the
                // iGPU on a source change, and applying sooner froze the screen (25 Aug). It also
                // coalesces the repeated StatusChange events Windows sends for one plug.
                await Task.Delay(3500);
                if (Volatile.Read(ref _resumeInFlight) != 0) return;
                if (eventId != Volatile.Read(ref _powerEventId) || _shuttingDown) return;

                await ApplyPowerSettingsAsync(isStartup: false, force: false);
                if (ChargeOnce.IsActive) { try { await ChargeOnce.EvaluateAsync(); } catch (Exception ex) { Logger.Warn("Battery charge once: power-event evaluation failed.", ex); } }
            }
            else if (e.Mode == PowerModes.Suspend)
            {
                // Keep suspend synchronous and fast: cancel pending resume/re-assert work and drop
                // the PawnIO handles before driver state turns stale across S3/S4.
                Volatile.Write(ref _resumeInFlight, 0);
                Interlocked.Increment(ref _reassertGeneration);
                Interlocked.Increment(ref _resumeEventId);
                PawnIo.CloseAll();
                ResetTelemetryHistorySamplers();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                Volatile.Write(ref _resumeInFlight, 1);
                try
                {
                    var resumeId = Interlocked.Increment(ref _resumeEventId);
                    // Cancel any coalesced StatusChange from the same wake burst so _wasOnAcPower
                    // still reflects the pre-suspend source and we do not apply twice.
                    Interlocked.Increment(ref _powerEventId);
                    Interlocked.Increment(ref _reassertGeneration);
                    var resumeUtc = DateTime.UtcNow;

                    Logger.Info("Power: resumed from sleep/hibernation; waiting to re-apply hardware state.");

                    // The dGPU driver and EC frequently reset offsets/limits across sleep. Give the
                    // driver a moment to come back, then force a full re-apply (including charge limit).
                    await Task.Delay(6000);
                    if (resumeId != Volatile.Read(ref _resumeEventId) || _shuttingDown) return;

                    // Cancel StatusChanges that arrived during the resume settle.
                    Interlocked.Increment(ref _powerEventId);
                    PawnIo.CloseAll();
                    ResetTelemetryHistorySamplers();

                    var resumeKind = PowerResumeDetector.DetectLastResume(resumeUtc);
                    var resumeDescription = resumeKind switch
                    {
                        PowerResumeKind.Hibernation => "hibernation (S4)",
                        PowerResumeKind.Sleep => "sleep (S3)",
                        _ => "unknown; treating as full resume"
                    };
                    Logger.Info($"Power: resume classified as {resumeDescription}.");

                    ResetFanRamp();
                    await ApplyPowerSettingsAsync(isStartup: false, force: true, isResume: true);
                    if (ChargeOnce.IsActive) { try { await ChargeOnce.EvaluateAsync(); } catch (Exception ex) { Logger.Warn("Battery charge once: power-event evaluation failed.", ex); } }
                    if (resumeId != Volatile.Read(ref _resumeEventId) || _shuttingDown) return;

                    _ = ReassertSavedModeAsync(
                        booted: resumeKind != PowerResumeKind.Sleep,
                        reason: resumeKind == PowerResumeKind.Hibernation ? "post-hibernation" : "post-resume");

                    if (!GpuPowerState.IsAsleep)
                        await _gpuManager.ApplyOnBootAsync(NvidiaGpuManager.TuningProfile());
                    else
                        Logger.Info("GPU OC: resume: the dGPU is asleep; offsets will apply when it wakes.");

                    // The dGPU/EC readback is back; reconcile the process set in case WMI events were
                    // missed while Windows was asleep.
                    if (_processWatcher is { IsRunning: true }) _processWatcher.Resync();
                    else _ = EvaluateAppProfilesAsync("resume", userChange: true);
                }
                finally
                {
                    Volatile.Write(ref _resumeInFlight, 0);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn("Power: state-change handler failed.", ex);
        }
    }

    /// <summary>
    /// A monitor was attached, removed or re-arranged. Windows drops a display's refresh rate when
    /// the topology changes, so re-assert the saved profile on the displays the user configured
    /// once the compositor settles. The apply is idempotent, so the event our own change raises
    /// resolves on the next pass without a loop.
    /// </summary>
    private async void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try
        {
            var eventId = Interlocked.Increment(ref _displayEventId);
            await Task.Delay(1200);
            if (eventId != Volatile.Read(ref _displayEventId) || _shuttingDown) return;

            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            DisplayManager.Apply(isOnline);
            RunOnUi(() => _monitorOverlay?.InvalidateLayout());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn("Display: settings-change handler failed.", ex);
        }
    }

    private static PowerProfile GetBasePowerProfile(bool isOnline)
    {
        PowerProfile profile;
        if (SettingsManager.Get("AutoSwitch", 0) == 1)
        {
            // A scene names the source's mode; without one, the old AC/DC slot still applies.
            if (SceneStore.AutoSwitchScene(isOnline) is { SetProfile: true } scene)
            {
                profile = AppProfileStore.ClampForThisMachine(scene.Profile);
            }
            else
            {
                var key = isOnline ? "LastAcPowerMode" : "LastDcPowerMode";
                profile = (PowerProfile)SettingsManager.Get(key, (int)(isOnline ? PowerProfile.Performance : PowerProfile.Quiet));
            }
        }
        else
        {
            profile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        }

        if (!Enum.IsDefined(profile))
            profile = PowerProfile.Performance;

        return AcerWmiManager.ClampModeForSource(profile, isOnline);
    }

    /// <summary>
    /// The profile the hardware should hold now: an app rule's target when one owns the mode,
    /// otherwise the user's AC/DC or last manual choice.
    /// </summary>
    private PowerProfile GetActivePowerProfile(bool isOnline)
    {
        var rule = _appRuleProfileValue;
        if (rule >= 0)
            return _appManualOverride ? _appAppliedProfile : (PowerProfile)rule;

        var baseProfile = GetBasePowerProfile(isOnline);
        var activeId = SceneStore.ActiveId;
        var activeScene = !string.IsNullOrEmpty(activeId)
            ? SceneStore.Load().FirstOrDefault(s => s.Id == activeId)
            : null;
        // An active scene wins over the AutoSwitch base, matching ReassertSavedModeAsync.
        var resolved = ResolveReassertProfile(null, activeScene, baseProfile);
        return activeScene is { SetProfile: true }
            ? AcerWmiManager.ClampModeForSource(AppProfileStore.ClampForThisMachine(resolved), isOnline)
            : resolved;
    }

    private static FanProfile GetBaseFan(bool isOnline)
    {
        if (SettingsManager.Get("AutoSwitch", 0) == 1)
        {
            if (SceneStore.AutoSwitchScene(isOnline) is { SetFan: true } scene)
            {
                return scene.Fan switch
                {
                    AppFanMode.Max => FanProfile.Max,
                    AppFanMode.Custom => FanProfile.Medium,
                    _ => FanProfile.Auto
                };
            }

            var key = isOnline ? "LastAcFanMode" : "LastDcFanMode";
            return Enum.TryParse(SettingsManager.Get(key, "Auto"), out FanProfile f) ? f : FanProfile.Auto;
        }

        return Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile f2) ? f2 : FanProfile.Auto;
    }

    /// <summary>The fan mode the hardware should hold: the rule's when it owns the fans, else the base.</summary>
    private FanProfile GetActiveFan(bool isOnline)
    {
        var fan = _appFanModeValue;
        if (fan >= 0)
            return _appManualFanOverride ? _appAppliedFan : (FanProfile)fan;

        return GetBaseFan(isOnline);
    }

    // The dashboard opening is the one action seen to un-stick a mode the EC ignored after logon:
    // faxcon's ANV16-41 (12 Dec, test.15) kept the mode key on Balanced through the startup apply, a
    // +120 s re-send and four shortcut writes, and applied the pending mode when the dashboard was
    // opened. The mechanism is not proven, so repeat the read-only startup probes the tray does not
    // make itself before each post-boot re-send. Nothing here writes.
    private static async Task WarmUpDashboardReadsAsync()
    {
        try
        {
            AcerCapabilitiesProvider.Refresh();
            _ = AcerWmiManager.GetLcdOverdrive();
            _ = AcerWmiManager.GetUsbCharging();
            _ = AcerWmiManager.GetSystemTelemetry();
            _ = await AcerWmiManager.ReadGpuMuxAsync().ConfigureAwait(false);
            _ = SystemInfoManager.GetBatteryHealth();
            if (!GpuPowerState.IsAsleep) _ = GpuThermalTarget.Read();
            Logger.Info("Power: dashboard read warm-up done before the post-boot mode re-send.");
        }
        catch (Exception ex)
        {
            Logger.Warn("Power: the dashboard read warm-up failed; re-sending the mode anyway.", ex);
        }
    }

    /// <summary>
    /// Re-sends the saved mode after the EC has settled. A boot or hibernation wake needs a +25 s first
    /// attempt because the dead window lasts about that long; a manual tray start or S3 sleep wake runs
    /// the same warm-up on a prompt schedule instead.
    /// </summary>
    private async Task ReassertSavedModeAsync(bool booted, string reason = "post-boot")
    {
        var generation = Interlocked.Increment(ref _reassertGeneration);
        try
        {
            if (AcerCapabilitiesProvider.Current.PowerModesConfigurationOnly)
            {
                Logger.Info(
                    $"Power: skipping the {reason} mode re-send; power modes are configuration " +
                    "baselines only on this firmware.");
                return;
            }

            var started = DateTime.UtcNow;
            var delays = booted
                ? new[] { TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(95), TimeSpan.FromSeconds(180) }
                : new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60) };
            for (var attempt = 1; attempt <= delays.Length; attempt++)
            {
                await Task.Delay(delays[attempt - 1]).ConfigureAwait(false);
                if (generation != Volatile.Read(ref _reassertGeneration) || _shuttingDown) return;

                await WarmUpDashboardReadsAsync().ConfigureAwait(false);

                await _powerGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (generation != Volatile.Read(ref _reassertGeneration) || _shuttingDown) return;

                    var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                    PowerProfile? ruleProfile = _appRuleProfileValue >= 0
                        ? (_appManualOverride ? _appAppliedProfile : (PowerProfile)_appRuleProfileValue)
                        : null;
                    var activeId = SceneStore.ActiveId;
                    var activeScene = ruleProfile is null && !string.IsNullOrEmpty(activeId)
                        ? SceneStore.Load().FirstOrDefault(candidate => candidate.Id == activeId)
                        : null;
                    var rawProfile = ResolveReassertProfile(ruleProfile, activeScene, GetBasePowerProfile(isOnline));
                    var profile = AcerWmiManager.ClampModeForSource(
                        ruleProfile is null && activeScene is { SetProfile: true }
                            ? AppProfileStore.ClampForThisMachine(rawProfile)
                            : rawProfile,
                        isOnline);
                    var elapsed = (int)Math.Round((DateTime.UtcNow - started).TotalSeconds);
                    if (await AcerWmiManager.SetPowerModeAsync(profile).ConfigureAwait(false))
                        Logger.Info($"Power: {reason} re-send #{attempt} of {profile} at +{elapsed}s accepted.");
                    else
                        Logger.Warn($"Power: {reason} re-send #{attempt} of {profile} at +{elapsed}s was refused.");
                }
                finally
                {
                    _powerGate.Release();
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Power: the {reason} re-assert failed.", ex);
        }
    }

    private async Task ApplyPowerSettingsAsync(bool isStartup, bool force, bool isResume = false)
    {
        await _powerGate.WaitAsync();
        try
        {
            if (_shuttingDown) return;
            _baseApplying = true;


            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var previousOnAcPower = _wasOnAcPower;

            // StatusChange fires more than once for a single plug/unplug. Only act on an
            // actual AC/DC transition unless the caller wants a forced re-apply (startup/resume).
            if (!isStartup && !force && previousOnAcPower.HasValue && previousOnAcPower.Value == isOnline)
                return;

            _wasOnAcPower = isOnline;

            // The power source may have changed, so re-probe the capabilities off the UI path: the
            // GPU card's charger hint reads a cached adapter status and must never probe a tick.
            var adapterRefresh = Task.Run(AcerCapabilitiesProvider.Refresh);

            var autoSwitch = SettingsManager.Get("AutoSwitch", 0) == 1;
            var appOwned = HasAnyAppRuleOwnership();
            Scene? targetScene = null;
            var targetOwner = SceneTuningOverlay.OwnerAuto;

            if (isResume)
            {
                var scenes = SceneStore.Load();
                var activeId = SceneStore.ActiveId;
                var autoSwitchId = autoSwitch ? SceneStore.AutoSwitchId(isOnline) : null;
                var autoSwitchScene = autoSwitchId is not null
                    ? scenes.FirstOrDefault(s => s.Id == autoSwitchId)
                    : null;
                var activeScene = !string.IsNullOrEmpty(activeId)
                    ? scenes.FirstOrDefault(s => s.Id == activeId)
                    : null;
                var choice = ChooseResumeScene(
                    autoSwitch,
                    appOwned,
                    previousOnAcPower,
                    isOnline,
                    activeId,
                    autoSwitchScene?.Id,
                    activeScene is not null);

                switch (choice)
                {
                    case ResumeSceneChoice.ActiveScene:
                        targetScene = activeScene;
                        targetOwner = SceneTuningOverlay.OwnerScene;
                        break;
                    case ResumeSceneChoice.AutoSwitch:
                        targetScene = autoSwitchScene;
                        targetOwner = SceneTuningOverlay.OwnerAuto;
                        break;
                }
            }
            else if (autoSwitch && !appOwned)
            {
                // The Auto-Switch scene, when one applies and no rule owns anything. Looked up once so
                // the GPU apply below can tell whether the scene already carried the offsets.
                targetScene = SceneStore.AutoSwitchScene(isOnline);
                targetOwner = SceneTuningOverlay.OwnerAuto;
            }

            var profile = AcerWmiManager.ClampModeForSource(GetActivePowerProfile(isOnline), isOnline);
            var fan = GetActiveFan(isOnline);
            if (targetScene is not null && targetOwner is SceneTuningOverlay.OwnerScene or SceneTuningOverlay.OwnerAuto)
            {
                if (targetScene.SetProfile)
                    profile = AcerWmiManager.ClampModeForSource(AppProfileStore.ClampForThisMachine(targetScene.Profile), isOnline);
                if (targetScene.SetFan && FanFor(targetScene.Fan) is { } sceneFan)
                    fan = sceneFan;
            }
            if (AcerWmiManager.FansLockedForMode(profile)) fan = FanProfile.Auto;

            SettingsManager.Save("LastFanMode", fan.ToString());

            Logger.Info($"Power: applying {profile} / fan {fan} on {(isOnline ? "AC" : "DC")} " +
                        $"(startup={isStartup}, resume={isResume}, force={force}).");

            // Always apply the selected power mode at startup, not only when AutoSwitch is on.
            // This was the main reason a saved mode/fan combo did not survive a reboot.
            // A startup or resume apply is the visible confirmation that the saved mode is back; allow the
            // LIGHT page's mode flash even when LastBlinkedMode survived with the same value (so the
            // physical Mode key LED recovers from the EC's post-hibernation default). Do not clear on
            // force alone because fan cycling passes force=true.
            if (isStartup || isResume) SettingsManager.Delete("LastBlinkedMode");

            // A refused write leaves the firmware on its own mode, so the saved one stays too.
            var modeApplied = await AcerWmiManager.SetPowerModeAsync(profile);
            if (modeApplied)
            {
                SettingsManager.Save("LastPowerMode", (int)profile);
                // A rule or preserved manual scene must not overwrite the AC/DC base; that is what it restores to on exit.
                if (!_appRuleOwned && targetOwner != SceneTuningOverlay.OwnerScene)
                    SettingsManager.Save(isOnline ? "LastAcPowerMode" : "LastDcPowerMode", (int)profile);
            }
            else
            {
                Logger.Warn($"Power: {profile} was refused; the saved mode is unchanged.");
            }

            if (fan == FanProfile.Medium)
            {
                // The background curve engine owns the fans when curve mode is on. Otherwise
                // apply the saved manual speeds.
                if (SettingsManager.Get("IsCurveModeEnabled", 0) != 1)
                {
                    var cpu = FanSafety.Clamp(SettingsManager.Get("CustomFanSpeedCpu", 50));
                    var gpu = FanSafety.Clamp(SettingsManager.Get("CustomFanSpeedGpu", 50));
                    await AcerWmiManager.SetCustomFansAsync(cpu, gpu);
                }
            }
            else
            {
                await AcerWmiManager.SetFansAsync(fan);
            }

            // Auto-Switch or preserved active scene on resume: the mode and fans above came from it,
            // and the rest of the bundle follows here. A rule's transient values are never overwritten.
            if (targetScene is not null)
            {
                _activeSceneProfileApplied = modeApplied;
                if (targetScene.SetCpu) await ApplySceneCpuAsync(targetScene, isOnline, targetOwner, targetScene.Id);
                if (!SceneSetsCpuLimits(targetScene)) await RestoreSceneCpuAsync("scene without CPU limits");
                if (!SceneSetsCpuBoost(targetScene) || SettingsManager.Get("ManageCpuPower", 0) != 1)
                    await RestoreSceneBoostAsync(SettingsManager.Get("ManageCpuPower", 0) != 1 ? "CPU power unmanaged" : "scene without CPU boost");
                if (targetScene.SetGpu) await ApplySceneGpuAsync(targetScene, targetOwner, targetScene.Id);
                if (!SceneSetsGpu(targetScene)) await RestoreSceneGpuAsync("scene without GPU tuning");
                if (targetScene.SetCoolBoost) ApplySceneCoolBoost(targetScene);
                if (targetScene.SetAudio && !string.IsNullOrWhiteSpace(targetScene.Audio))
                    await ApplyAppRuleAudioAsync(targetScene.Audio, targetOwner == SceneTuningOverlay.OwnerAuto ? "auto-switch" : "scene");

                // Only the active id is written (not the request), or the scene watcher would
                // apply the whole bundle a second time.
                SettingsManager.Save(SceneStore.ActiveKey, targetScene.Id);
                _lastSceneSyncUtc = DateTime.UtcNow;
                var sceneText = targetScene.SetProfile
                    ? $"{targetScene.Name} \u00b7 {Loc.T(profile.ToString())}"
                    : targetScene.Name;
                if (!modeApplied) sceneText += " \u00b7 " + Loc.T("NOT APPLIED");

                ShowStatusOsd(
                    modeApplied ? Color.FromArgb(167, 139, 250) : Color.FromArgb(224, 30, 55),
                    Loc.T("SCENE"),
                    sceneText);
            }

            if (SettingsManager.Get("ManageCpuPower", 0) == 1)
                await CpuPowerManager.ApplyProfileLimitsAsync(profile, isOnline);
            else
                await CpuPowerManager.RestoreOriginalAsync();

            DisplayManager.Apply(isOnline);

            // Charge limit is a hardware latch with no readback: the toggle shows the saved
            // setting, not what the EC holds. Re-assert it on every power event (startup, resume
            // and AC/DC), because an EC reset on a charger change otherwise leaves it off while
            // the setup page still says on. The write is cheap and idempotent.
            var configuredChargeLimit = SettingsManager.Get("ChargeLimit", 0) == 1;
            var chargeOnceActive = ChargeOnce.IsActive;
            var chargeLimit = ChargeOnce.EffectiveLimitEnabled(configuredChargeLimit, chargeOnceActive);
            if (chargeOnceActive && configuredChargeLimit)
                Logger.Info("Battery charge once: 80% limit released while charge-once is active.");
            await AcerWmiManager.SetChargeLimitAsync(chargeLimit);

            ResetFanRamp();

            // The cap is bounded by the mode's own request, so it is applied only after the mode and
            // the EC's limits have settled - and re-applied here on every startup, resume and
            // adapter change, because the firmware puts its own value back on resume. Only the
            // values come from the tuning profile; the ceilings stay the active mode's own.
            // The GPU repair follows the tuning profile the same way: a mode change leaves tuning alone.
            // While CPU tuning is off nothing is written here: the restore already ran when the toggle went off.
            SchedulePostModeReassert(profile, isOnline, adapterRefresh);
        }
        catch (Exception ex)
        {
            Logger.Error("Power: failed to apply hardware settings.", ex);
        }
        finally
        {
            _baseApplying = false;
            _powerGate.Release();
        }
    }

    /// <summary>Schedules the settled 1.5s re-assert after a mode apply; awake dGPU only, never wakes it.</summary>
    private void SchedulePostModeReassert(PowerProfile profile, bool isOnline, Task? adapterRefresh = null)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            if (_shuttingDown) return;
            if (SettingsManager.Get("ManageCpuPower", 0) == 1)
                CpuPowerCap.Reassert(profile, CpuPowerCap.TuningProfile(), modeChanged: true);
            if (isOnline)
            {
                if (adapterRefresh is not null)
                {
                    try { await adapterRefresh.ConfigureAwait(false); } catch { }
                }
                if (_shuttingDown) return;
                CpuPowerCap.RestoreAcCeilingIfStale(profile, SettingsManager.Get("ManageCpuPower", 0) == 1);
            }
            if (GpuPowerState.IsAsleep) return;
            GpuThermalTarget.Reassert(NvidiaGpuManager.TuningProfile());
            if (GpuPowerState.IsAsleep) return;
            GpuClockLimit.Reassert(NvidiaGpuManager.TuningProfile());
        });
    }

    /// <summary>
    /// Matches the enabled rules against the running processes. One snapshot per tick; the first
    /// rule in the list wins. Applying a rule snapshots the mode and fans to restore and stops
    /// overwriting the AC/DC slots, so reverting cannot restore the game profile by accident.
    /// Power and fans are owned independently: a rule may change one or both.
    /// </summary>
    private async Task EvaluateAppProfilesAsync(string reason, bool userChange = false)
    {
        await _appProfileGate.WaitAsync();
        try
        {
            await EvaluateAppProfilesCoreAsync(reason, userChange);
        }
        finally
        {
            _appProfileGate.Release();
        }
    }

    private async Task EvaluateAppProfilesCoreAsync(string reason, bool userChange)
    {
        if (_shuttingDown) return;

        if (!AppProfileStore.Enabled)
        {
            if (HasAnyAppRuleOwnership()) await RestoreAppRuleAsync("app profiles disabled");
            else ClearStaleRestore();
            return;
        }

        var rules = AppProfileStore.Load();
        if (!rules.Exists(r => r.Enabled))
        {
            if (HasAnyAppRuleOwnership()) await RestoreAppRuleAsync("no enabled rules");
            else ClearStaleRestore();
            return;
        }

        var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;

        // A manual change while a rule owns the setting becomes the restore target, so the engine
        // does not fight the user. A new winning app clears both overrides.
        if (_appRuleOwned && !_appProfileApplying)
        {
            var current = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
            if (Enum.IsDefined(current) && current != _appAppliedProfile)
            {
                _appManualOverride = true;
                _appRestoreProfile = current;
                _appAppliedProfile = current;
                Logger.Info($"App profiles: manual {current} wins until the active app changes.");
            }
        }

        if (_appFanOwned && !_appFanApplying)
        {
            var currentFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile f)
                ? f
                : FanProfile.Auto;
            if (currentFan != _appAppliedFan)
            {
                _appManualFanOverride = true;
                _appRestoreFan = currentFan;
                _appAppliedFan = currentFan;
                Logger.Info($"App profiles: manual fan {currentFan} wins until the active app changes.");
            }
        }

        // Reading DTS costs a short-lived helper process, so only look for a manual preset change
        // when a person could have made one; process events are our own apply/restore traffic.
        if (userChange && _appAudioOwned && !_appAudioApplying)
        {
            var currentAudio = await Task.Run(() => DtsTrueHarmony.Read()?.CurrentBase ?? "");
            if (currentAudio.Length > 0 &&
                !string.Equals(currentAudio, _appAppliedAudio, StringComparison.OrdinalIgnoreCase))
            {
                _appManualAudioOverride = true;
                _appRestoreAudio = currentAudio;
                _appAppliedAudio = currentAudio;
                Logger.Info($"App profiles: manual sound {DtsTrueHarmony.LabelFor(currentAudio)} " +
                            "wins until the active app changes.");
            }
        }

        // Boost and CoolBoost have no profile of their own, so a manual change is compared with the
        // value the rule applied; like the mode and fans it then becomes the restore target.
        if (_appAppliedBoost >= 0)
        {
            var boostNow = CpuPowerManager.GetBoostModeSnapshot();
            var currentBoost = isOnline ? boostNow.AcValue : boostNow.DcValue;
            if (currentBoost.HasValue && currentBoost.Value != _appAppliedBoost)
            {
                _appRestoreBoost = currentBoost.Value;
                _appAppliedBoost = currentBoost.Value;
                SettingsManager.Save(AppProfileStore.BoostRestoreKey, _appRestoreBoost);
                Logger.Info($"App profiles: manual boost {currentBoost.Value} wins until the active app changes.");
            }
        }

        if (_appAppliedCoolBoost is { } appliedCool && AcerWmiManager.CoolBoostSupported &&
            AcerWmiManager.GetCoolBoost() is { } coolNow && coolNow != appliedCool)
        {
            _appRestoreCoolBoost = coolNow;
            _appAppliedCoolBoost = coolNow;
            SettingsManager.Save(AppProfileStore.CoolBoostRestoreKey, coolNow ? 1 : 0);
            Logger.Info($"App profiles: manual CoolBoost {(coolNow ? "on" : "off")} wins until the active app changes.");
        }

        HashSet<string> running;
        try
        {
            running = CurrentRunningNames();
        }
        catch (Exception ex)
        {
            Logger.Warn("App profiles: could not enumerate processes.", ex);
            return;
        }

        // A rule is a scene: one without a scene (or whose scene was deleted) is inactive rather
        // than falling back to its old mode/fan/sound fields.
        var index = rules.FindIndex(rule =>
            !string.IsNullOrEmpty(rule.SceneId) && running.Contains(rule.MatchName));
        if (index < 0)
        {
            if (HasAnyAppRuleOwnership()) await RestoreAppRuleAsync("app closed");
            else ClearStaleRestore();
            return;
        }

        var rule = rules[index];

        // A rule may name a scene: its parts replace the rule's own mode, fans and sound, and carry
        // the CPU, GPU and CoolBoost settings the rule fields cannot express.
        var scene = SceneStore.Load().FirstOrDefault(candidate => candidate.Id == rule.SceneId);
        if (scene is null)
        {
            if (HasAnyAppRuleOwnership()) await RestoreAppRuleAsync("scene missing");
            else ClearStaleRestore();
            return;
        }

        var target = scene.SetProfile ? AppProfileStore.ClampForThisMachine(scene.Profile) : (PowerProfile?)null;
        var targetFan = scene.SetFan ? FanFor(scene.Fan) : null;
        var targetAudio = scene.SetAudio && !string.IsNullOrWhiteSpace(scene.Audio) ? scene.Audio : null;

        var newSession = !HasAnyAppRuleOwnership();
        var winnerChanged = !newSession && _appRuleIndex != index;

        // Reading DTS costs a helper process; the base is captured while the power switch runs.
        Task<string>? audioBase = null;

        if (winnerChanged)
        {
            // A new app takes over: its rule wins over any manual setting for the previous one.
            _appManualOverride = false;
            _appManualFanOverride = false;
            _appManualAudioOverride = false;
            SnapshotAppBoostCoolBoost(scene, isOnline);
        }

        if (newSession)
        {
            // A tray restart during a game loses the live bases; the saved values survive it.
            var savedPower = SettingsManager.Get(AppProfileStore.RestoreKey, -1);
            _appRestoreProfile = savedPower >= 0 && Enum.IsDefined((PowerProfile)savedPower)
                ? (PowerProfile)savedPower
                : GetBasePowerProfile(isOnline);
            SettingsManager.Save(AppProfileStore.RestoreKey, (int)_appRestoreProfile);

            var savedFan = SettingsManager.Get(AppProfileStore.FanRestoreKey, "");
            _appRestoreFan = Enum.TryParse<FanProfile>(savedFan, out var restoredFan)
                ? restoredFan
                : GetBaseFan(isOnline);
            SettingsManager.Save(AppProfileStore.FanRestoreKey, _appRestoreFan.ToString());

            var savedAudio = SettingsManager.Get(AppProfileStore.AudioRestoreKey, "");
            if (!string.IsNullOrWhiteSpace(savedAudio))
            {
                _appRestoreAudio = savedAudio;
            }
            else if (!string.IsNullOrWhiteSpace(targetAudio))
            {
                // Start the read beside the power switch; the sound is untouched until the audio
                // block runs, so the value is still the pre-rule one and nothing waits for it.
                audioBase = Task.Run(() => DtsTrueHarmony.Read()?.CurrentBase ?? "");
            }

            var savedBoost = SettingsManager.Get(AppProfileStore.BoostRestoreKey, -1);
            _appRestoreBoost = savedBoost >= 0 ? savedBoost : -1;

            var savedCoolBoost = SettingsManager.Get(AppProfileStore.CoolBoostRestoreKey, -1);
            _appRestoreCoolBoost = savedCoolBoost >= 0 ? savedCoolBoost == 1 : null;

            // Take the live values the scene is about to change, so leaving the app puts them back.
            // Only when unset: a snapshot surviving a tray restart is the true pre-rule value.
            SnapshotAppBoostCoolBoost(scene, isOnline);

            _appStartupSweepDone = true;
        }

        _appRuleIndex = index;
        _appActiveName = rule.DisplayName;

        // --- power --------------------------------------------------------------------------]
        if (target is { } profileTarget)
        {
            var clampedTarget = AcerWmiManager.ClampModeForSource(profileTarget, isOnline);
            if (!_appManualOverride && (!_appRuleOwned || clampedTarget != _appAppliedProfile))
            {
                Logger.Info($"App profiles: {rule.Executable} -> {clampedTarget}.");
                _appProfileApplying = true;
                try
                {
                    if (await ApplyAppRuleProfileAsync(clampedTarget))
                    {
                        _appRuleOwned = true;
                        _appRuleProfileValue = (int)clampedTarget;
                        _appAppliedProfile = clampedTarget;
                        if (newSession) ShowRuleOsd(rule.DisplayName, clampedTarget);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error("App profiles: the mode switch failed.", ex);
                }
                finally
                {
                    _appProfileApplying = false;
                }
            }
        }
        else if (_appRuleOwned)
        {
            // The scene does not set the mode: hand it back rather than leaving the previous rule's
            // mode in place with ownership cleared.
            _appRuleOwned = false;
            _appRuleProfileValue = -1;
            _appManualOverride = false;
            SettingsManager.Delete(AppProfileStore.RestoreKey);

            var baseProfile = AcerWmiManager.ClampModeForSource(GetBasePowerProfile(isOnline), isOnline);
            _appProfileApplying = true;
            try
            {
                if (await ApplyAppRuleProfileAsync(baseProfile))
                    _appAppliedProfile = baseProfile;
            }
            catch (Exception ex)
            {
                Logger.Error("App profiles: the mode release failed.", ex);
            }
            finally
            {
                _appProfileApplying = false;
            }
        }

        // --- fans ---------------------------------------------------------------------------
        if (targetFan is null)
        {
            if (_appFanOwned)
            {
                var restoreFan = ChooseFanRestore(isOnline);
                var manual = _appManualFanOverride;
                _appFanOwned = false;
                _appFanModeValue = -1;
                _appManualFanOverride = false;
                SettingsManager.Delete(AppProfileStore.FanRestoreKey);

                if (!manual)
                {
                    Logger.Info($"App profiles: fans restored to {restoreFan}.");
                    _appFanApplying = true;
                    try
                    {
                        if (await ApplyAppRuleFanAsync(restoreFan))
                            _appAppliedFan = EffectiveFanFor(restoreFan);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("App profiles: the fan restore failed.", ex);
                    }
                    finally
                    {
                        _appFanApplying = false;
                    }
                }
            }
        }
        else
        {
            var fan = targetFan.Value;
            if (!_appFanOwned)
            {
                if (!newSession)
                {
                    _appRestoreFan = GetBaseFan(isOnline);
                    SettingsManager.Save(AppProfileStore.FanRestoreKey, _appRestoreFan.ToString());
                }

                _appFanOwned = true;
                _appManualFanOverride = false;
            }

            var effectiveFan = EffectiveFanFor(fan);
            if (!_appManualFanOverride && (!_appAppliedFan.Equals(effectiveFan) || _appFanModeValue < 0))
            {
                Logger.Info($"App profiles: fans -> {effectiveFan}.");
                _appFanApplying = true;
                try
                {
                    if (await ApplyAppRuleFanAsync(effectiveFan))
                    {
                        _appFanModeValue = (int)effectiveFan;
                        _appAppliedFan = effectiveFan;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error("App profiles: the fan switch failed.", ex);
                }
                finally
                {
                    _appFanApplying = false;
                }
            }
        }

        // --- sound --------------------------------------------------------------------------
        if (audioBase is not null)
        {
            _appRestoreAudio = await audioBase;
            if (!string.IsNullOrWhiteSpace(_appRestoreAudio))
                SettingsManager.Save(AppProfileStore.AudioRestoreKey, _appRestoreAudio);
        }

        if (targetAudio is null)
        {
            if (_appAudioOwned)
            {
                var restoreAudio = _appRestoreAudio;
                var manualAudio = _appManualAudioOverride;
                _appAudioOwned = false;
                _appManualAudioOverride = false;
                _appAppliedAudio = "";
                SettingsManager.Delete(AppProfileStore.AudioRestoreKey);

                if (!manualAudio && !string.IsNullOrWhiteSpace(restoreAudio))
                    await ApplyAppRuleAudioAsync(restoreAudio, "app-rule-restore");
            }
        }
        else
        {
            if (!_appAudioOwned)
            {
                if (!newSession)
                {
                    _appRestoreAudio = await Task.Run(() => DtsTrueHarmony.Read()?.CurrentBase ?? "");
                    if (!string.IsNullOrWhiteSpace(_appRestoreAudio))
                        SettingsManager.Save(AppProfileStore.AudioRestoreKey, _appRestoreAudio);
                }

                _appAudioOwned = true;
                _appManualAudioOverride = false;
            }

            if (!_appManualAudioOverride &&
                !string.Equals(_appAppliedAudio, targetAudio, StringComparison.OrdinalIgnoreCase))
            {
                _appAudioApplying = true;
                try
                {
                    if (await ApplyAppRuleAudioAsync(targetAudio, "app-rule"))
                        _appAppliedAudio = targetAudio;
                }
                finally
                {
                    _appAudioApplying = false;
                }
            }
        }

        // --- scene tuning --------------------------------------------------------------------]
        if (scene is not null && (newSession || winnerChanged))
        {
            var cpuApplied = true;
            if (scene.SetCpu) cpuApplied = await ApplySceneCpuAsync(scene, isOnline, SceneTuningOverlay.OwnerApp, scene.Id);
            if (!SceneSetsCpuLimits(scene)) await RestoreSceneCpuAsync("scene without CPU limits");
            if (scene.SetGpu) await ApplySceneGpuAsync(scene, SceneTuningOverlay.OwnerApp, scene.Id);
            if (!SceneSetsGpu(scene)) await RestoreSceneGpuAsync("scene without GPU tuning");
            var coolBoostApplied = !scene.SetCoolBoost || ApplySceneCoolBoost(scene);

            _appAppliedBoost = scene.SetCpu && scene.CpuBoost >= 0 && cpuApplied ? scene.CpuBoost : -1;
            _appAppliedCoolBoost = scene.SetCoolBoost && coolBoostApplied ? scene.CoolBoostOn : null;
        }

        // Keep the active label current for fan-only changes and name edits.
        var label = _appManualOverride
            ? $"{rule.DisplayName} \u2192 {_appAppliedProfile} (manual)"
            : ActiveRuleText(rule, target);
        if (!string.Equals(SettingsManager.Get(AppProfileStore.ActiveKey, ""), label, StringComparison.Ordinal))
            SettingsManager.Save(AppProfileStore.ActiveKey, label);
    }

    /// <summary>
    /// Applies a TrueHarmony preset for a rule; false when DTS could not take it. Sound is optional,
    /// so a failure is logged and the rule's power/fan work continues.
    /// </summary>
    private async Task<bool> ApplyAppRuleAudioAsync(string preset, string source)
    {
        var (applied, message) = await Task.Run(() => DtsTrueHarmony.Set(preset));
        if (applied is null)
        {
            Logger.Warn($"App profiles: {source}: sound {preset} was not applied ({message}).");
            return false;
        }

        Logger.Info($"App profiles: {source}: sound -> {message}.");
        return true;
    }

    /// <summary>
    /// Snapshots the live boost/CoolBoost before a rule changes them, only when no snapshot is
    /// already held (a restart survivor or the first rule's value is the restore target).
    /// </summary>
    private void SnapshotAppBoostCoolBoost(Scene scene, bool isOnline)
    {
        if (scene.SetCoolBoost && _appRestoreCoolBoost is null && AcerWmiManager.CoolBoostSupported &&
            AcerWmiManager.GetCoolBoost() is { } coolBoost)
        {
            _appRestoreCoolBoost = coolBoost;
            SettingsManager.Save(AppProfileStore.CoolBoostRestoreKey, coolBoost ? 1 : 0);
        }

        if (scene.SetCpu && scene.CpuBoost >= 0 && _appRestoreBoost < 0)
        {
            var boostSnapshot = CpuPowerManager.GetBoostModeSnapshot();
            var currentBoost = isOnline ? boostSnapshot.AcValue : boostSnapshot.DcValue;
            if (currentBoost.HasValue)
            {
                _appRestoreBoost = currentBoost.Value;
                SettingsManager.Save(AppProfileStore.BoostRestoreKey, _appRestoreBoost);
            }
        }
    }

    private async Task RestoreAppRuleAsync(string reason)
    {
        var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        var powerOwned = _appRuleOwned;
        var fanOwned = _appFanOwned;
        var audioOwned = _appAudioOwned;

        // With AutoSwitch on the AC/DC slots were never touched, so they are the truthful base;
        // with it off the saved snapshots are the base because Last*Mode holds the rule value.
        var powerTarget = powerOwned
            ? AppProfileStore.ClampForThisMachine(_appManualOverride
                ? _appRestoreProfile
                : SettingsManager.Get("AutoSwitch", 0) == 1
                    ? GetBasePowerProfile(isOnline)
                    : _appRestoreProfile)
            : (PowerProfile?)null;
        var fanTarget = fanOwned ? ChooseFanRestore(isOnline) : (FanProfile?)null;
        var audioTarget = audioOwned && !string.IsNullOrWhiteSpace(_appRestoreAudio)
            ? _appRestoreAudio
            : null;

        var previousPower = _appAppliedProfile;
        var previousFan = _appAppliedFan;
        var previousAudio = _appAppliedAudio;
        _appRuleOwned = false;
        _appRuleProfileValue = -1;
        _appRuleIndex = -1;
        _appManualOverride = false;
        _appActiveName = "";
        _appStartupSweepDone = true;
        _appFanOwned = false;
        _appFanModeValue = -1;
        _appManualFanOverride = false;
        _appAudioOwned = false;
        _appManualAudioOverride = false;
        _appAppliedAudio = "";
        SettingsManager.Save(AppProfileStore.ActiveKey, "");
        SettingsManager.Delete(AppProfileStore.RestoreKey);
        SettingsManager.Delete(AppProfileStore.FanRestoreKey);
        SettingsManager.Delete(AppProfileStore.AudioRestoreKey);

        Logger.Info($"App profiles: {reason}; restoring {powerTarget?.ToString() ?? "mode untouched"}/" +
                    $"{fanTarget?.ToString() ?? "fans untouched"}/" +
                    $"{audioTarget ?? "sound untouched"} (was {previousPower}/{previousFan}/{previousAudio}).");

        if (powerTarget is { } power)
        {
            var clampedPower = AcerWmiManager.ClampModeForSource(power, isOnline);
            try
            {
                if (await ApplyAppRuleProfileAsync(clampedPower))
                    _appAppliedProfile = clampedPower;
            }
            catch (Exception ex)
            {
                Logger.Error("App profiles: the mode restore failed.", ex);
            }
        }

        if (fanTarget is { } fan)
        {
            try
            {
                if (await ApplyAppRuleFanAsync(fan))
                    _appAppliedFan = EffectiveFanFor(fan);
            }
            catch (Exception ex)
            {
                Logger.Error("App profiles: the fan restore failed.", ex);
            }
        }

        if (audioTarget is { } audio)
        {
            if (await ApplyAppRuleAudioAsync(audio, "app-rule-restore"))
                _appAppliedAudio = audio;
        }

        if (_appRestoreCoolBoost is { } coolBoostRestore)
        {
            if (AcerWmiManager.CoolBoostSupported && AcerWmiManager.SetCoolBoost(coolBoostRestore))
                Logger.Info($"App profiles: CoolBoost restored to {(coolBoostRestore ? "on" : "off")}.");
        }

        _appRestoreCoolBoost = null;
        _appAppliedCoolBoost = null;
        SettingsManager.Delete(AppProfileStore.CoolBoostRestoreKey);

        if (_appRestoreBoost >= 0)
        {
            var boostRestore = await CpuPowerManager.ApplyBoostModeAsync(isOnline, _appRestoreBoost);
            if (!boostRestore.Success)
                Logger.Warn($"App profiles: processor boost not restored: {boostRestore.Message}");
        }

        _appRestoreBoost = -1;
        _appAppliedBoost = -1;
        SettingsManager.Delete(AppProfileStore.BoostRestoreKey);

        if (SceneTuningOverlay.CpuOwner == SceneTuningOverlay.OwnerApp)
            await RestoreSceneCpuAsync("app rule closed");
        if (SceneTuningOverlay.GpuOwner == SceneTuningOverlay.OwnerApp)
            await RestoreSceneGpuAsync("app rule closed");
    }

    /// <summary>The fan a request actually lands on: a mode that locks fans (Eco) forces Auto.</summary>
    internal static FanProfile EffectiveFanFor(FanProfile fan, bool fansLocked) =>
        fansLocked ? FanProfile.Auto : fan;

    private static FanProfile EffectiveFanFor(FanProfile fan)
    {
        var active = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        return EffectiveFanFor(fan, AcerWmiManager.FansLockedForMode(active));
    }

    private async Task<bool> ApplyAppRuleFanAsync(FanProfile fan)
    {
        await _powerGate.WaitAsync();
        try
        {
            if (_shuttingDown) return false;

            // Eco keeps the fans on Auto, whatever a scene or rule asked for.
            fan = EffectiveFanFor(fan);

            if (fan == FanProfile.Medium)
            {
                // Curve mode owns the fans once LastFanMode says Medium; otherwise the saved
                // manual speeds are the custom mode.
                if (SettingsManager.Get("IsCurveModeEnabled", 0) != 1)
                {
                    var cpu = FanSafety.Clamp(SettingsManager.Get("CustomFanSpeedCpu", 50));
                    var gpu = FanSafety.Clamp(SettingsManager.Get("CustomFanSpeedGpu", 50));
                    await AcerWmiManager.SetCustomFansAsync(cpu, gpu);
                }
            }
            else
            {
                await AcerWmiManager.SetFansAsync(fan);
            }

            SettingsManager.Save("LastFanMode", fan.ToString());
            ResetFanRamp();
            return true;
        }
        finally
        {
            _powerGate.Release();
        }
    }

    private static FanProfile? FanFor(AppFanMode mode) => mode switch
    {
        AppFanMode.Auto => FanProfile.Auto,
        AppFanMode.Max => FanProfile.Max,
        AppFanMode.Custom => FanProfile.Medium,
        _ => null
    };

    private FanProfile ChooseFanRestore(bool isOnline) =>
        _appManualFanOverride
            ? _appRestoreFan
            : SettingsManager.Get("AutoSwitch", 0) == 1
                ? GetBaseFan(isOnline)
                : _appRestoreFan;


    /// <summary>Applies just the parts a profile owns; fans, charge and display are not per-app.</summary>
    private async Task<bool> ApplyAppRuleProfileAsync(PowerProfile profile)
    {
        await _powerGate.WaitAsync();
        try
        {
            if (_shuttingDown) return false;

            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            profile = AcerWmiManager.ClampModeForSource(profile, isOnline);
            if (!await AcerWmiManager.SetPowerModeAsync(profile))
            {
                Logger.Warn($"Power: {profile} was refused for an app rule or scene; the saved mode is unchanged.");
                return false;
            }

            SettingsManager.Save("LastPowerMode", (int)profile);

            // A rule's mode change does not move the CPU cap or the GPU tuning: both follow their
            // tuning profile, which only an explicit cap or GPU action writes.

            if (SettingsManager.Get("ManageCpuPower", 0) == 1)
                await CpuPowerManager.ApplyProfileLimitsAsync(profile, isOnline);

            ResetFanRamp();
            return true;
        }
        finally
        {
            _powerGate.Release();
        }
    }

    private static HashSet<string> RunningProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                names.Add(process.ProcessName);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally
            {
                process.Dispose();
            }
        }

        return names;
    }

    private HashSet<string> CurrentRunningNames()
    {
        var watcher = _processWatcher;
        return watcher is { IsRunning: true } ? watcher.RunningNames() : RunningProcessNames();
    }

    private void StartAppProfileEngine()
    {
        SceneTuningOverlay.RestoreOnStartup();

        ReloadAppWatchNames();

        _ = EvaluateAppProfilesAsync("startup", userChange: true);

        Task.Run(() =>
        {
            var handles = new WaitHandle[] { _appProfileChanged, _engineCts.Token.WaitHandle };
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    if (WaitHandle.WaitAny(handles) != 0) break;
                    ReloadAppWatchNames();
                    _ = EvaluateAppProfilesAsync("settings changed", userChange: true);
                }
            }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
        });
    }

    private string _lastSceneRequest = "";

    /// <summary>False until the startup apply has run; the scene tracker waits for it.</summary>
    private bool _startupApplyDone;

    /// <summary>True while a scene is being applied, so its own writes are not read as a manual edit.</summary>
    private bool _sceneApplying;

    /// <summary>True while the tray applies the base profile, which is not a user edit either.</summary>
    private bool _baseApplying;

    /// <summary>When the active scene was last compared with the live settings.</summary>
    private DateTime _lastSceneSyncUtc = DateTime.MinValue;

    /// <summary>Reading processor boost costs a power-scheme query, so it is compared less often.</summary>
    private DateTime _lastSceneBoostSyncUtc = DateTime.MinValue;

    /// <summary>
    /// Whether the active scene's profile write actually succeeded in this session. A refused
    /// apply leaves the firmware on its old mode, so sync must not record that stale mode as an
    /// edit to the scene. False until a successful apply.
    /// </summary>
    private bool _activeSceneProfileApplied;

    /// <summary>An empty active id only means deleted once the startup/base/scene apply has finished writing it back; during the boot Auto-Switch apply it is still in flight.</summary>
    internal static bool ShouldEndDeletedScene(bool startupApplyDone, bool baseApplying, bool sceneApplying, string? activeId) => startupApplyDone && !baseApplying && !sceneApplying && string.IsNullOrEmpty(activeId);

    /// <summary>Any app-rule ownership, including CPU/GPU overlay and boost/CoolBoost-only rules.</summary>
    internal static bool HasAnyAppRuleOwnership(bool ruleOwned, bool fanOwned, bool audioOwned,
        bool cpuAppOwned, bool gpuAppOwned, int appliedBoost, bool hasAppliedCoolBoost) =>
        ruleOwned || fanOwned || audioOwned || cpuAppOwned || gpuAppOwned ||
        appliedBoost >= 0 || hasAppliedCoolBoost;

    private bool HasAnyAppRuleOwnership() => HasAnyAppRuleOwnership(
        _appRuleOwned, _appFanOwned, _appAudioOwned,
        SceneTuningOverlay.CpuOwner == SceneTuningOverlay.OwnerApp,
        SceneTuningOverlay.GpuOwner == SceneTuningOverlay.OwnerApp,
        _appAppliedBoost, _appAppliedCoolBoost is not null);

    /// <summary>Sync the power mode only from a successful apply, compared with the clamped scene profile.</summary>
    internal static bool ShouldSyncSceneProfile(bool setProfile, bool profileApplySucceeded, bool currentIsDefined,
        PowerProfile current, PowerProfile expectedClamped) =>
        setProfile && profileApplySucceeded && currentIsDefined && current != expectedClamped;

    /// <summary>Fans locked by the mode (Eco) are forced to Auto; that forced value is not a scene edit.</summary>
    internal static bool ShouldSyncSceneFan(bool setFan, bool fansLocked) => setFan && !fansLocked;

    /// <summary>CPU limits sync only when CPU power is managed and the scene actually sets limits (boost-only scenes keep boost sync only).</summary>
    internal static bool ShouldSyncCpuLimits(bool manageCpuPower, bool sceneSetsCpuLimits) =>
        manageCpuPower && sceneSetsCpuLimits;

    /// <summary>
    /// GPU sync needs the overlay (so the tuning profile is the scene's) or, after a dashboard
    /// commit cleared it, a tuning profile that still matches the active mode. Never when asleep:
    /// sync reads only saved keys, but an asleep dGPU's saved tuning is left for the wake re-assert.
    /// </summary>
    internal static bool ShouldSyncGpuTuning(bool setGpu, bool clockManagementEnabled, bool gpuActive,
        bool gpuAsleep, bool tuningProfileMatchesActiveMode) =>
        setGpu && clockManagementEnabled && !gpuAsleep && (gpuActive || tuningProfileMatchesActiveMode);

    /// <summary>Compares live GPU values with the scene's clamped offsets, so a stored negative is preserved when it is not allowed now.</summary>
    internal static bool GpuTuningDiffersFromScene(int liveCore, int liveMemory, int liveThermal, int liveClock,
        int clampedSceneCore, int clampedSceneMemory, int sceneThermal, int sceneClock) =>
        liveCore != clampedSceneCore || liveMemory != clampedSceneMemory ||
        liveThermal != sceneThermal || liveClock != sceneClock;

    /// <summary>
    /// The offsets to record back into a scene: live values, except a stored negative is kept
    /// when negative offsets are not allowed now, so a thermal/clock-only sync cannot overwrite
    /// it with the clamped live value.
    /// </summary>
    internal static (int Core, int Memory) GpuOffsetsToRecord(int sceneCore, int sceneMemory,
        int liveCore, int liveMemory, bool negativeAdvancedAllowed) =>
        (!negativeAdvancedAllowed && sceneCore < 0 ? sceneCore : liveCore,
         !negativeAdvancedAllowed && sceneMemory < 0 ? sceneMemory : liveMemory);

    internal enum ResumeSceneChoice
    {
        None,
        AutoSwitch,
        ActiveScene
    }

    /// <summary>
    /// Chooses which scene bundle to re-apply on resume without clobbering a manual scene when
    /// Auto-Switch is enabled and the power source did not change across sleep/hibernation.
    /// </summary>
    internal static ResumeSceneChoice ChooseResumeScene(
        bool autoSwitchEnabled,
        bool appRuleOwnsAnything,
        bool? wasOnAcPower,
        bool isOnline,
        string? activeSceneId,
        string? autoSwitchSceneId,
        bool activeSceneExists)
    {
        if (appRuleOwnsAnything)
            return ResumeSceneChoice.None;

        var sourceChanged = wasOnAcPower.HasValue && wasOnAcPower.Value != isOnline;
        if (autoSwitchEnabled)
        {
            if (sourceChanged)
                return ResumeSceneChoice.AutoSwitch;

            if (!string.IsNullOrEmpty(activeSceneId) &&
                activeSceneExists &&
                !string.Equals(activeSceneId, autoSwitchSceneId, StringComparison.Ordinal))
                return ResumeSceneChoice.ActiveScene;

            return ResumeSceneChoice.AutoSwitch;
        }

        if (!string.IsNullOrEmpty(activeSceneId) && activeSceneExists)
            return ResumeSceneChoice.ActiveScene;

        return ResumeSceneChoice.None;
    }

    /// <summary>Resolves the mode a delayed re-assert should send without reverting an active scene or app rule.</summary>
    internal static PowerProfile ResolveReassertProfile(
        PowerProfile? appRuleProfile,
        Scene? activeScene,
        PowerProfile baseProfile)
    {
        if (appRuleProfile is { } rule)
            return rule;

        if (activeScene is { SetProfile: true })
            return activeScene.Profile;

        return baseProfile;
    }

    /// <summary>
    /// Follows the scene the dashboards ask for. One setting is polled twice a second instead of
    /// adding another cross-process event: it is a registry read and the response has to feel like a
    /// click. The id is remembered so a scene applies once, not on every tick.
    /// </summary>
    private void StartSceneWatcher()
    {
        // "Active" means applied in this session. After a restart the hardware holds the base
        // profile, not the scene, and a stale marker would let the tracker record that base as an
        // edit a few seconds later.
        SettingsManager.Save(SceneStore.ActiveKey, "");

        _lastSceneRequest = SceneStore.Request;

        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    await timer.WaitForNextTickAsync(_engineCts.Token);

                    // A manual change to a setting the active scene owns becomes the scene's new
                    // value. Cheap registry reads, throttled to every two seconds.
                    if (DateTime.UtcNow - _lastSceneSyncUtc >= TimeSpan.FromSeconds(2))
                    {
                        _lastSceneSyncUtc = DateTime.UtcNow;
                        try
                        {
                            SyncActiveSceneFromManualChanges();
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn("Scenes: tracking a manual change failed.", ex);
                        }

                        // A scene deleted while it was active never gets an end; its overlay would
                        // otherwise keep the mode's own tuning replaced. End* clears the owner, so
                        // this fires once and not on every tick.
                        // During the boot Auto-Switch apply ActiveScene is not written yet, so an empty id there is not a deletion.
                        if (ShouldEndDeletedScene(_startupApplyDone, _baseApplying, _sceneApplying, SceneStore.ActiveId))
                        {
                            if (SceneTuningOverlay.CpuOwner is SceneTuningOverlay.OwnerScene or SceneTuningOverlay.OwnerAuto)
                                await RestoreSceneCpuAsync("active scene deleted");
                            if (SceneTuningOverlay.GpuOwner is SceneTuningOverlay.OwnerScene or SceneTuningOverlay.OwnerAuto)
                                await RestoreSceneGpuAsync("active scene deleted");
                            await RestoreSceneBoostAsync("active scene deleted");
                        }
                    }

                    // The request changes on every click; the active id only when the choice does,
                    // so applying the same scene again still re-runs the bundle.
                    var request = SceneStore.Request;
                    if (string.Equals(request, _lastSceneRequest, StringComparison.Ordinal)) continue;
                    _lastSceneRequest = request;
                    var id = request.Split('|')[0];
                    if (string.IsNullOrEmpty(id)) continue;

                    try
                    {
                        await ApplySceneAsync(id);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Scenes: applying one failed.", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>
    /// Applies one scene as a bundle: the profile first (it owns the fan ramp, the CPU limits and the
    /// thermal targets), then the fans, the scene's own CPU and GPU parts, and the sound preset, each
    /// only when the scene sets it.
    /// </summary>
    private async Task ApplySceneAsync(string id)
    {
        if (_shuttingDown) return;

        var scene = SceneStore.Load().FirstOrDefault(candidate => candidate.Id == id);
        if (scene is null) return;

        _sceneApplying = true;
        try
        {
            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            Logger.Info($"Scene: applying '{scene.Name}'.");

            var mode = scene.SetProfile
                ? AcerWmiManager.ClampModeForSource(AppProfileStore.ClampForThisMachine(scene.Profile), isOnline)
                : AcerWmiManager.ClampModeForSource(GetActivePowerProfile(isOnline), isOnline);

            var profileApplied = !scene.SetProfile || await ApplyAppRuleProfileAsync(mode);
            _activeSceneProfileApplied = profileApplied;

            // Eco keeps the fans on Auto even when the scene does not set a fan mode.
            if (AcerWmiManager.FansLockedForMode(mode))
                await ApplyAppRuleFanAsync(FanProfile.Auto);
            else if (scene.SetFan && FanFor(scene.Fan) is { } fan)
                await ApplyAppRuleFanAsync(fan);

            if (scene.SetCpu)
                await ApplySceneCpuAsync(scene, isOnline, SceneTuningOverlay.OwnerScene, scene.Id);
            if (!SceneSetsCpuLimits(scene))
                await RestoreSceneCpuAsync("scene without CPU limits");
            if (!SceneSetsCpuBoost(scene) || SettingsManager.Get("ManageCpuPower", 0) != 1)
                await RestoreSceneBoostAsync(SettingsManager.Get("ManageCpuPower", 0) != 1 ? "CPU power unmanaged" : "scene without CPU boost");

            if (scene.SetGpu)
                await ApplySceneGpuAsync(scene, SceneTuningOverlay.OwnerScene, scene.Id);
            if (!SceneSetsGpu(scene))
                await RestoreSceneGpuAsync("scene without GPU tuning");

            if (scene.SetCoolBoost)
                ApplySceneCoolBoost(scene);

            if (scene.SetAudio && !string.IsNullOrWhiteSpace(scene.Audio))
                await ApplyAppRuleAudioAsync(scene.Audio, "scene");

            ShowStatusOsd(
                profileApplied ? Color.FromArgb(167, 139, 250) : Color.FromArgb(224, 30, 55),
                Loc.T("SCENE"),
                scene.SetProfile
                    ? $"{scene.Name} \u00b7 {Loc.T(mode.ToString())}" + (profileApplied ? "" : " \u00b7 " + Loc.T("NOT APPLIED"))
                    : scene.Name);
        }
        finally
        {
            _sceneApplying = false;
            _lastSceneSyncUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Keeps the active scene truthful: a setting the scene owns that the user changed by hand - the
    /// DASH mode pills, a fan mode, the GPU page - becomes the scene's new value, rather than being
    /// reverted on the next apply. Transient app-rule ownership is not a user edit, so it is skipped.
    /// </summary>
    private void SyncActiveSceneFromManualChanges()
    {
        // Before the startup apply runs, the live values are the pre-apply ones; comparing them with
        // the active scene would record them as a manual edit (this rewrote a scene's fan to Auto
        // whenever a tray started while that scene was marked active).
        if (_sceneApplying || _baseApplying || !_startupApplyDone || _shuttingDown) return;
        if (HasAnyAppRuleOwnership()) return;
        // An app rule's transient overlay is not a scene edit either; its close restores it.
        if (SceneTuningOverlay.CpuOwner == SceneTuningOverlay.OwnerApp ||
            SceneTuningOverlay.GpuOwner == SceneTuningOverlay.OwnerApp) return;
        if (_appProfileApplying || _appFanApplying || _appAudioApplying) return;

        // A click or a save has already written what the next apply should use, and the hardware
        // still holds the previous bundle until the request loop runs. Comparing now would record
        // those old values into the scene and then apply them back: this is what reverted a freshly
        // activated Daily occasion to the profile it was leaving.
        if (!string.Equals(SceneStore.Request, _lastSceneRequest, StringComparison.Ordinal)) return;

        var savedAt = SceneStore.SavedAt;
        if (DateTime.UtcNow - savedAt < TimeSpan.FromSeconds(2)) return;

        var active = SceneStore.ActiveId;
        if (string.IsNullOrEmpty(active)) return;

        var scenes = SceneStore.Load();
        var scene = scenes.FirstOrDefault(candidate => candidate.Id == active);
        if (scene is null) return;

        var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        var changed = false;

        var currentMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)scene.Profile);
        var expectedMode = AcerWmiManager.ClampModeForSource(
            AppProfileStore.ClampForThisMachine(scene.Profile), isOnline);
        if (ShouldSyncSceneProfile(scene.SetProfile, _activeSceneProfileApplied, Enum.IsDefined(currentMode), currentMode, expectedMode))
        {
            scene.Profile = currentMode;
            changed = true;
        }

        if (ShouldSyncSceneFan(scene.SetFan, AcerWmiManager.FansLockedForMode(currentMode)))
        {
            var current = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile fan)
                ? fan
                : FanProfile.Auto;
            var mapped = current switch
            {
                FanProfile.Max => AppFanMode.Max,
                FanProfile.Medium => AppFanMode.Custom,
                _ => AppFanMode.Auto
            };

            if (mapped != scene.Fan)
            {
                scene.Fan = mapped;
                changed = true;
            }
        }

        // The GPU values in force belong to the tuning profile, not the active power mode: reading
        // LastPowerMode here copied the switched-to mode's saved tuning into the active scene.
        var profile = NvidiaGpuManager.TuningProfile();

        // After a dashboard commit cleared the overlay, the tuning profile is the active mode;
        // propagation is still wanted then, but only while that mode is the scene's expected mode.
        var expectedSceneMode = scene.SetProfile ? expectedMode : currentMode;
        if (ShouldSyncGpuTuning(scene.SetGpu, NvidiaGpuManager.IsClockManagementEnabled(),
                SceneTuningOverlay.GpuActive, GpuPowerState.IsAsleep, profile == expectedSceneMode))
        {
            var core = SettingsManager.Get($"GpuCore_{profile}", 0);
            var memory = SettingsManager.Get($"GpuMemory_{profile}", 0);
            var thermal = GpuThermalTarget.SavedFor(profile);
            var clock = GpuClockLimit.SavedFor(profile);

            // Compare against the clamped scene offsets: when negative offsets are not allowed,
            // a stored negative compares equal to the clamped live value. And when another field
            // (thermal/clock) does differ, record the stored negatives back rather than the
            // clamped live offsets, so they survive the write.
            var clampedCore = NvidiaGpuManager.ClampOffsets(scene.GpuCore, scene.GpuMemory, out var clampedMemory);
            if (GpuTuningDiffersFromScene(core, memory, thermal, clock,
                    clampedCore, clampedMemory, scene.GpuThermal, scene.GpuClock))
            {
                (scene.GpuCore, scene.GpuMemory) = GpuOffsetsToRecord(
                    scene.GpuCore, scene.GpuMemory, core, memory, NvidiaGpuManager.NegativeOffsetsAllowed);
                scene.GpuThermal = thermal;
                scene.GpuClock = clock;
                changed = true;
            }
        }

        var syncCpuLimits = ShouldSyncCpuLimits(SettingsManager.Get("ManageCpuPower", 0) == 1, SceneSetsCpuLimits(scene));
        if (syncCpuLimits && PawnIo.HasAmdCpu)
        {
            var cap = CpuPowerCap.SavedAmdFor(CpuPowerCap.TuningProfile());

            if (cap.PptWatts != scene.CpuPl1 || cap.EdcAmps != scene.CpuPl2 || cap.TdcAmps != scene.CpuTdc)
            {
                scene.CpuPl1 = cap.PptWatts;
                scene.CpuPl2 = cap.EdcAmps;
                scene.CpuTdc = cap.TdcAmps;
                changed = true;
            }
        }
        else if (syncCpuLimits && PawnIo.HasIntelCpu)
        {
            // The caps in force belong to the CPU tuning profile as well: a manual APPLY/RESET on the
            // card becomes the scene's new pair, while a mode change leaves the scene's pair alone.
            var cap = CpuPowerCap.SavedFor(CpuPowerCap.TuningProfile());

            if (cap.Pl1 != scene.CpuPl1 || cap.Pl2 != scene.CpuPl2)
            {
                scene.CpuPl1 = cap.Pl1;
                scene.CpuPl2 = cap.Pl2;
                changed = true;
            }
        }

        if (SettingsManager.Get("ManageCpuPower", 0) == 1 && scene.SetCpu && scene.CpuBoost >= 0 &&
            DateTime.UtcNow - _lastSceneBoostSyncUtc >= TimeSpan.FromSeconds(10))
        {
            _lastSceneBoostSyncUtc = DateTime.UtcNow;

            var snapshot = CpuPowerManager.GetBoostModeSnapshot();
            var current = isOnline ? snapshot.AcValue : snapshot.DcValue;

            if (current.HasValue && current.Value != scene.CpuBoost)
            {
                scene.CpuBoost = current.Value;
                scene.CpuBoostName = CpuPowerManager.CanonicalBoostModeName(
                    current.Value,
                    snapshot.Options.FirstOrDefault(option => option.Value == current.Value)?.Name ?? "");
                changed = true;
            }
        }

        if (!changed) return;

        // The dashboard may have clicked or saved while the comparison ran; its write wins.
        if (!string.Equals(SceneStore.Request, _lastSceneRequest, StringComparison.Ordinal)) return;
        if (!string.Equals(SceneStore.ActiveId, active, StringComparison.Ordinal)) return;
        if (SceneStore.SavedAt != savedAt) return;

        SceneStore.Save(scenes);
        Logger.Info($"Scenes: '{scene.Name}' now records the changed setting.");
    }
    internal static bool SceneSetsCpuBoost(Scene scene) => scene.SetCpu && scene.CpuBoost >= 0;

    /// <summary>Whether a scene asks for CPU limits this machine can write.</summary>
    private static bool SceneSetsCpuLimits(Scene scene) =>
        scene.SetCpu && PawnIo.HasSupportedCpu && (scene.CpuPl1 > 0 || scene.CpuPl2 > 0 || scene.CpuTdc > 0);

    /// <summary>Whether a scene asks for GPU tuning and Nitrous manages GPU clocks.</summary>
    private static bool SceneSetsGpu(Scene scene) =>
        scene.SetGpu && NvidiaGpuManager.IsClockManagementEnabled();

    /// <summary>
    /// A scene's CPU part: the processor boost mode on every board, plus package power limits on
    /// Intel (MSR 0x610) or AMD SMU (PPT/EDC/TDC) where PawnIO is present. The limits are overlaid on
    /// top of the active mode's own values, which are snapshotted so they return when the scene ends.
    /// </summary>
    /// <returns>True when the boost part applied (or none was asked for); false when CPU power is unmanaged or the boost write failed.</returns>
    private async Task<bool> ApplySceneCpuAsync(Scene scene, bool isOnline, string owner, string sceneId)
    {
        if (SettingsManager.Get("ManageCpuPower", 0) != 1)
        {
            SceneTuningOverlay.EndCpu();
            return false;
        }

        var boostApplied = true;
        if (scene.CpuBoost >= 0)
        {
            if (scene.CpuBoost == 0)
                Logger.Warn($"Scene: '{scene.Name}' disables processor boost; the CPU stays at base clock.");

            if (!string.Equals(owner, SceneTuningOverlay.OwnerApp, StringComparison.Ordinal) &&
                !SceneTuningOverlay.BoostActive(isOnline))
            {
                try
                {
                    var snapshot = CpuPowerManager.GetBoostModeSnapshot();
                    var current = isOnline ? snapshot.AcValue : snapshot.DcValue;
                    if (current.HasValue)
                        SceneTuningOverlay.BeginBoost(isOnline, current.Value);
                    else
                        Logger.Warn($"Scene: could not read the {(isOnline ? "AC" : "DC")} boost before applying '{scene.Name}'.");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Scene: could not read the {(isOnline ? "AC" : "DC")} boost before applying '{scene.Name}'.", ex);
                }
            }

            var boost = await CpuPowerManager.ApplyBoostModeAsync(isOnline, scene.CpuBoost);
            boostApplied = boost.Success;
            if (!boost.Success) Logger.Warn($"Scene: processor boost not applied: {boost.Message}");
        }

        if (!PawnIo.HasSupportedCpu) return boostApplied;

        var profile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

        if (PawnIo.HasAmdCpu)
        {
            if (scene.CpuPl1 <= 0 && scene.CpuPl2 <= 0 && scene.CpuTdc <= 0) return boostApplied;

            SceneTuningOverlay.BeginCpu(profile, owner, sceneId);
            CpuPowerCap.SaveAmdFor(profile, scene.CpuPl1, scene.CpuPl2, scene.CpuTdc);

            var amdResult = CpuPowerCap.ApplyAmd(
                profile,
                scene.CpuPl1 > 0 ? scene.CpuPl1 : null,
                scene.CpuPl2 > 0 ? scene.CpuPl2 : null,
                scene.CpuTdc > 0 ? scene.CpuTdc : null);
            if (!amdResult.Ok) Logger.Warn($"Scene: AMD CPU power limits not applied: {amdResult.Message}");
            return boostApplied;
        }

        if (scene.CpuPl1 <= 0 && scene.CpuPl2 <= 0) return boostApplied;

        SceneTuningOverlay.BeginCpu(profile, owner, sceneId);
        CpuPowerCap.SaveFor(profile, scene.CpuPl1, scene.CpuPl2);

        var result = CpuPowerCap.Apply(profile, scene.CpuPl1, scene.CpuPl2);
        if (!result.Ok) Logger.Warn($"Scene: CPU power limits not applied: {result.Message}");
        return boostApplied;
    }

    /// <summary>
    /// Puts the active mode's own CPU limits back after a scene that no longer sets them. The mode's
    /// saved cap decides whether the register follows the mode or goes back to no cap.
    /// </summary>
    private async Task RestoreSceneCpuAsync(string reason)
    {
        if (SettingsManager.Get("ManageCpuPower", 0) != 1)
        {
            SceneTuningOverlay.EndCpu();
            return;
        }

        if (!SceneTuningOverlay.CpuActive) return;

        SceneTuningOverlay.EndCpu();
        var current = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

        if (PawnIo.HasAmdCpu)
        {
            if (CpuPowerCap.SavedAmdFor(current) == default)
                await Task.Run(() => CpuPowerCap.ResetAmd(current));
            else
                await Task.Run(() => CpuPowerCap.Reassert(current, current, modeChanged: true));
        }
        else if (PawnIo.HasSupportedCpu)
        {
            if (CpuPowerCap.SavedFor(current) == new CpuPowerCap.Limits(0, 0))
                await Task.Run(() => CpuPowerCap.Reset(current));
            else
                await Task.Run(() => CpuPowerCap.Reassert(current, current, modeChanged: true));
        }

        Logger.Info($"Scene tuning: {reason}; {current} own CPU limits restored.");
    }

    /// <summary>Puts back the boost a scene overrode, per side; a no-op when no snapshot is held.</summary>
    private async Task RestoreSceneBoostAsync(string reason)
    {
        foreach (var (side, label) in new[] { (true, "AC"), (false, "DC") })
        {
            if (!SceneTuningOverlay.EndBoost(side, out var baseline) || baseline < 0) continue;

            var result = await CpuPowerManager.ApplyBoostModeAsync(side, baseline);
            if (result.Success)
                Logger.Info($"Scene tuning: {reason}; {label} CPU boost restored to {baseline}.");
            else
                Logger.Warn($"Scene tuning: {reason}; {label} CPU boost not restored: {result.Message}");
        }
    }

    /// <summary>
    /// A scene's GPU part. Everything is overlaid on the profile the scene leaves active, whose own
    /// values are snapshotted so the watchdog and a mode change keep the right numbers afterwards.
    /// </summary>
    private async Task ApplySceneGpuAsync(Scene scene, string owner, string sceneId)
    {
        if (!NvidiaGpuManager.IsClockManagementEnabled())
        {
            Logger.Info("Scene: GPU tuning skipped; Nitrous does not manage GPU clocks.");
            return;
        }

        var profile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

        // A scene can hold a negative from when the capability was on; save what the policy allows,
        // so the watchdog and the card agree with the value that is actually written.
        var core = NvidiaGpuManager.ClampOffsets(scene.GpuCore, scene.GpuMemory, out var memory);

        SceneTuningOverlay.BeginGpu(profile, owner, sceneId);
        _gpuManager.SaveCustomProfileOc(profile, core, memory);
        GpuThermalTarget.SaveFor(profile, scene.GpuThermal);
        GpuClockLimit.SaveFor(profile, scene.GpuClock);

        if (GpuPowerState.IsAsleep)
        {
            Logger.Info($"Scene: GPU tuning saved for {profile}; the dGPU is asleep so hardware writes will apply when it wakes.");
            return;
        }

        await _gpuManager.ApplyPowerProfileOcAsync(profile, allowStockReset: true, source: "scene");

        var thermal = GpuThermalTarget.Apply(scene.GpuThermal > 0 ? scene.GpuThermal : null);
        if (!thermal.Ok) Logger.Warn($"Scene: GPU thermal target not applied: {thermal.Message}");

        var clock = GpuClockLimit.Apply(scene.GpuClock > 0 ? scene.GpuClock : null, core);
        if (!clock.Ok) Logger.Warn($"Scene: GPU clock cap not applied: {clock.Message}");
    }

    /// <summary>Puts the active mode's own GPU tuning back after a scene that no longer sets it.</summary>
    private async Task RestoreSceneGpuAsync(string reason)
    {
        if (!SceneTuningOverlay.GpuActive) return;

        SceneTuningOverlay.EndGpu();
        var current = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

        if (GpuPowerState.IsAsleep)
        {
            Logger.Info($"Scene tuning: {reason}; {current} own GPU tuning restored, the dGPU is asleep.");
            return;
        }

        await _gpuManager.ApplyPowerProfileOcAsync(current, allowStockReset: true, source: "scene-restore");
        GpuThermalTarget.Reassert(current);
        GpuClockLimit.Reassert(current);

        Logger.Info($"Scene tuning: {reason}; {current} own GPU tuning restored.");
    }

    /// <summary>CoolBoost where APGeAction function 7 is it; nothing on a model without the function. False when unsupported or refused.</summary>
    private static bool ApplySceneCoolBoost(Scene scene)
    {
        if (!AcerWmiManager.CoolBoostSupported)
        {
            Logger.Info("Scene: CoolBoost is not on this model; skipping.");
            return false;
        }

        var applied = AcerWmiManager.SetCoolBoost(scene.CoolBoostOn);
        if (!applied)
            Logger.Warn("Scene: the firmware refused the CoolBoost change.");
        return applied;
    }


    private void StartAppProfilePollingFallback()
    {
        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    await timer.WaitForNextTickAsync(_engineCts.Token);

                    try
                    {
                        await EvaluateAppProfilesAsync("fallback poll");
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("App profiles: fallback evaluation failed.", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void ReloadAppWatchNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in AppProfileStore.Load())
        {
            if (!rule.Enabled) continue;
            names.Add(rule.MatchName);
            executables.Add(rule.Executable);
        }

        _appWatchNames = names;

        var changed = !_appWatchExecutables.SetEquals(executables);
        _appWatchExecutables = executables;

        // With no rules there is nothing to watch. Leaving the WMI subscription up makes every
        // process start/stop on the system land in the tray, and each event carries native memory
        // that made an idle tray grow by tens of MB per minute.
        if (executables.Count == 0)
        {
            _processWatcher?.Dispose();
            _processWatcher = null;
            return;
        }

        if (_processWatcher is null)
        {
            StartProcessWatcher();
        }
        else if (changed)
        {
            // The watched names are part of the WQL query, so a change means resubscribing.
            _processWatcher.Dispose();
            _processWatcher = null;
            StartProcessWatcher();
        }
    }

    private void StartProcessWatcher()
    {
        _processWatcher = new ProcessEventWatcher();
        _processWatcher.ProcessChanged += OnProcessChanged;
        _processWatcher.Resynced += OnProcessResynced;

        if (!_processWatcher.Start(_appWatchExecutables))
        {
            Logger.Warn("App profiles: process events unavailable; using the polling fallback.");
            _processWatcher.Dispose();
            _processWatcher = null;

            if (!_appProfilePollingStarted)
            {
                _appProfilePollingStarted = true;
                StartAppProfilePollingFallback();
            }
        }
    }

    private void OnProcessChanged(string name, bool started)
    {
        if (!_appWatchNames.Contains(name)) return;

        // A start event already added the name to the count and can be evaluated immediately; a
        // WMI start can arrive before the process is visible to a fresh snapshot, so do not scan.
        // A stop event is where packaged apps leave a stale count: reconcile against the live
        // process table for this one event, then evaluate.
        if (!started && _processWatcher is { IsRunning: true })
        {
            _processWatcher.Resync();
            return;
        }

        _ = EvaluateAppProfilesAsync(started ? "process started" : "process stopped");
    }

    private void OnProcessResynced() => _ = EvaluateAppProfilesAsync("process resync");

    private void ShowRuleOsd(string app, PowerProfile profile)
    {
        var title = string.IsNullOrWhiteSpace(app) ? Loc.T(profile.ToString()).ToUpperInvariant() : app.ToUpperInvariant();
        ShowStatusOsd(ModeColors.For(profile),
            Loc.F("APP PROFILE \u00b7 {0}", Loc.T(profile.ToString()).ToUpperInvariant()), title);
    }

    private static string ActiveRuleText(AppProfileRule rule, PowerProfile? profile)
    {
        var text = profile is { } active ? $"{rule.DisplayName} \u2192 {active}" : rule.DisplayName;

        // A rule without a scene never becomes active, so the old fan/sound suffixes are gone.
        return string.IsNullOrEmpty(rule.SceneId) ? text : text + " \u00b7 scene";
    }

    /// <summary>No app is running at tray start: saved restore values are stale.</summary>
    private void ClearStaleRestore()
    {
        if (_appStartupSweepDone) return;
        _appStartupSweepDone = true;
        SettingsManager.Delete(AppProfileStore.RestoreKey);
        SettingsManager.Delete(AppProfileStore.FanRestoreKey);
        SettingsManager.Delete(AppProfileStore.AudioRestoreKey);
        SettingsManager.Delete(AppProfileStore.BoostRestoreKey);
        SettingsManager.Delete(AppProfileStore.CoolBoostRestoreKey);
        _appAppliedBoost = -1;
        _appAppliedCoolBoost = null;
        // A previous tray may have been killed while a rule was active; the new tray has no
        // matching app, so the label must not keep claiming one.
        SettingsManager.Save(AppProfileStore.ActiveKey, "");
    }

    private void ReloadHotkeys()
    {
        if (_shuttingDown) return;

        _hotkeys.UnregisterAll(
            HK_CYCLE_POWER, HK_CYCLE_FAN, HK_SCREEN_SYNC, HK_SOUND_SYNC, HK_NEXT_EFFECT,
            HK_NVIDIA_APP, HK_APP_PROFILES, HK_MUTE_MIC, HK_TOGGLE_OVERLAY, HK_CYCLE_SCENE, HK_DASHBOARD);

        RegisterSavedHotkey("Hotkey_CyclePower", HK_CYCLE_POWER);
        RegisterSavedHotkey("Hotkey_CycleScene", HK_CYCLE_SCENE);
        RegisterSavedHotkey("Hotkey_Dashboard", HK_DASHBOARD);
        RegisterSavedHotkey("Hotkey_CycleFan", HK_CYCLE_FAN);
        RegisterSavedHotkey("Hotkey_NvidiaApp", HK_NVIDIA_APP);
        RegisterSavedHotkey("Hotkey_AppProfiles", HK_APP_PROFILES);
        RegisterSavedHotkey("Hotkey_MuteMic", HK_MUTE_MIC);
        RegisterSavedHotkey("Hotkey_ToggleOverlay", HK_TOGGLE_OVERLAY);
        // Registered whether or not a vendor tool was found: detection can fail at logon, when the
        // Start apps list is not populated yet, and the press resolves it then. It also must not
        // live inside a lighting branch - a single-colour keyboard has no zones and would skip it.

        if (LightingZoned())
        {
            RegisterSavedHotkey("Hotkey_ScreenSync", HK_SCREEN_SYNC);
            RegisterSavedHotkey("Hotkey_NextEffect", HK_NEXT_EFFECT);
        }

        if (SoundSyncAvailable())
            RegisterSavedHotkey("Hotkey_SoundSync", HK_SOUND_SYNC);

        _registeredCycleHotkey = SettingsManager.Get("Hotkey_CyclePower", "");
        _registeredDashboardHotkey = SettingsManager.Get("Hotkey_Dashboard", "");
    }

    /// <summary>Any action that needs the OSD, so the tray only pays for it when it is used.</summary>
    private static bool AnyOsdHotkey()
    {
        string[] keys =
        {
            "Hotkey_CyclePower", "Hotkey_CycleScene", "Hotkey_CycleFan", "Hotkey_ScreenSync",
            "Hotkey_SoundSync", "Hotkey_NextEffect", "Hotkey_MuteMic",
            "Hotkey_ToggleOverlay"
        };

        foreach (var key in keys)
            if (!string.IsNullOrEmpty(SettingsManager.Get(key, "")))
                return true;

        return false;
    }

    private void RegisterSavedHotkey(string settingKey, int id)
    {
        var saved = SettingsManager.Get(settingKey, "");
        if (string.IsNullOrEmpty(saved)) return;

        if (!HotkeyBinding.TryParse(saved, out var modifiers, out var virtualKey))
        {
            Logger.Warn($"Hotkey: ignoring invalid binding for {settingKey}: '{saved}'.");
            return;
        }

        if (!_hotkeys.Register(id, modifiers, virtualKey))
            Logger.Warn($"Hotkey: registration failed for {settingKey} ({HotkeyBinding.Format(saved)}).");
        else
            Logger.Info($"Hotkey: {settingKey} bound to {HotkeyBinding.Format(saved)}.");
    }

    private void OnCustomHotkeyPressed(int id)
    {
        switch (id)
        {
            case HK_CYCLE_POWER:
                _ = CyclePowerModeAsync();
                break;
            case HK_CYCLE_SCENE:
                if (SceneStore.NextSceneId(SceneStore.Load(), SceneStore.ActiveId) is { } nextSceneId)
                    SceneStore.SetActive(nextSceneId);
                break;
            case HK_CYCLE_FAN:
                _ = CycleFanModeAsync();
                break;
            case HK_SCREEN_SYNC:
                ToggleLightingSync(LightingSync.SourceScreen);
                break;
            case HK_SOUND_SYNC:
                ToggleLightingSync(LightingSync.SourceSound);
                break;
            case HK_NEXT_EFFECT:
                CycleLightingEffect();
                break;
            case HK_DASHBOARD:
                ShowDashboard();
                break;
            case HK_NVIDIA_APP:
                NvidiaTools.Open();
                break;
            case HK_APP_PROFILES:
                _ = ToggleAppProfilesAsync();
                break;
            case HK_MUTE_MIC:
                ToggleMicrophoneMute();
                break;
            case HK_TOGGLE_OVERLAY:
                ToggleMonitorOverlayFromHotkey();
                break;
        }
    }

    /// <summary>The inputs this hotkey muted, so the next press restores only those.</summary>
    private static readonly HashSet<string> MicMutedByHotkey = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last Mode-key press, so the firmware's press-and-release pair is one step.</summary>
    private DateTime _lastModeKey;    private readonly object _modeKeyGate = new();

    /// <summary>
    /// The physical Mode key, raised by the firmware event on the WMI models and by the raw HID
    /// report on models like the AN16S-61. The cycle is the one the hotkey uses, so the two never
    /// disagree about the mode.
    ///
    /// The firmware sends the press and its release (values 4 and 5); a press that arrives within
    /// 400 ms of the last is the same one, which also merges the two transports on a model that
    /// raises both. The HID path checks for NitroSense before calling this, because NitroSense
    /// applies the key itself and the mode must not move twice.
    /// </summary>
    private void OnModeKeyPressed()
    {
        if (_shuttingDown) return;

        lock (_modeKeyGate)
        {
            var now = DateTime.UtcNow;
            if (now - _lastModeKey < TimeSpan.FromMilliseconds(400)) return;
            _lastModeKey = now;
        }

        _ = Task.Run(async () =>
        {
            try { await CyclePowerModeAsync(); }
            catch (Exception ex) { Logger.Warn("Power: the mode key could not change the mode.", ex); }
        });
    }

    private void OnWindowsKeyLockPressed(bool locked)
    {
        if (_shuttingDown) return;
        Logger.Info($"Windows key lock: {(locked ? "locked" : "unlocked")} by Fn + Win.");
        ShowStatusOsd(locked ? Color.FromArgb(255, 69, 58) : Color.FromArgb(167, 139, 250),
            Loc.T("WINDOWS KEY"), Loc.T(locked ? "LOCKED" : "UNLOCKED"));
        WindowsKeyLockChangeSignal.Notify();
    }

    private void OnTouchpadChanged(bool enabled)
    {
        if (_shuttingDown) return;
        Logger.Info($"Touchpad: {(enabled ? "enabled" : "disabled")} by firmware event.");
        ShowStatusOsd(enabled ? Color.FromArgb(167, 139, 250) : Color.FromArgb(255, 69, 58),
            Loc.T("TOUCHPAD"), Loc.T(enabled ? "ENABLED" : "DISABLED"));
    }

    /// <summary>
    /// The raw-HID Mode key. NitroSense applies the same key on this generation, and the report
    /// arrives whether or not it is running, so stepping here too would move the mode twice for one
    /// press. Only act when the OEM app is not there to do it.
    /// </summary>
    private void OnHidModeKeyPressed(object? sender, EventArgs e)
    {
        if (IsOemSenseRunning())
        {
            Logger.Info("Mode key: NitroSense is running; leaving the step to it.");
            return;
        }

        OnModeKeyPressed();
    }

    private static bool IsOemSenseRunning()
    {
        foreach (var name in new[] { "NitroSense", "PredatorSense" })
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch (InvalidOperationException) { continue; }
            catch (System.ComponentModel.Win32Exception) { continue; }

            if (processes.Length == 0) continue;
            foreach (var process in processes) process.Dispose();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Flips the app-profiles master switch from the hotkey. Turning it on starts the engine;
    /// turning it off restores whatever the active rule was holding. The dashboard follows the
    /// setting on its next tick.
    /// </summary>
    private async Task ToggleAppProfilesAsync()
    {
        if (_shuttingDown) return;

        var enabled = !AppProfileStore.Enabled;
        AppProfileStore.SetEnabled(enabled);

        var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        ShowStatusOsd(ModeColors.For(GetActivePowerProfile(isOnline)),
            Loc.T("APP PROFILES \u00b7 HOTKEY"), Loc.T(enabled ? "ON" : "OFF"));

        Logger.Info($"App profiles: {(enabled ? "enabled" : "disabled")} by hotkey.");
        AppProfileChangeSignal.Notify();
        await EvaluateAppProfilesAsync(enabled ? "hotkey enabled" : "hotkey disabled", userChange: true);
    }

    private async Task CyclePowerModeAsync()
    {
        if (_shuttingDown) return;

        PowerProfile nextProfile;
        await _powerGate.WaitAsync();
        try
        {
            if (_shuttingDown) return;

            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var currentProfile = GetActivePowerProfile(isOnline);

            // On battery the cycle stays inside the modes an unplugged machine should reach by
            // tapping the key: Quiet, Balanced and Eco where the controller has it. The louder
            // modes are not in it. A machine that arrives here already in Performance or Turbo
            // (an app rule, or just unplugged) steps down to Quiet.
            nextProfile = isOnline
                ? currentProfile switch
                {
                    PowerProfile.Quiet => PowerProfile.Balanced,
                    PowerProfile.Balanced => PowerProfile.Performance,
                    PowerProfile.Performance => AcerWmiManager.IsTurboModeSupported() ? PowerProfile.Turbo : PowerProfile.Quiet,
                    _ => PowerProfile.Quiet
                }
                : currentProfile == PowerProfile.Balanced
                    ? (AcerWmiManager.IsModeAllowed(PowerProfile.Eco, false)
                        ? PowerProfile.Eco
                        : PowerProfile.Quiet)
                    : PowerProfile.Balanced;
        }
        finally
        {
            _powerGate.Release();
        }

        await ApplyPowerModeAsync(nextProfile);
    }

    private async Task ApplyPowerModeAsync(PowerProfile target)
    {
        if (_shuttingDown) return;

        await _powerGate.WaitAsync();
        try
        {
            if (_shuttingDown) return;

            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var acDcKey = isOnline ? "LastAcPowerMode" : "LastDcPowerMode";
            var nextProfile = AcerWmiManager.ClampModeForSource(target, isOnline);

            try
            {
                var applied = await AcerWmiManager.SetPowerModeAsync(nextProfile).ConfigureAwait(false);

                if (!applied)
                {
                    // The EC can report success while holding another mode, or refuse outright.
                    // Nothing is saved, so the settings keep describing what the machine runs.
                    Logger.Warn($"Power: {nextProfile} was refused; the firmware kept its mode.");
                    ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("POWER MODE"),
                        Loc.F("{0} NOT APPLIED", Loc.T(nextProfile.ToString()).ToUpperInvariant()));
                }
                else
                {
                    SettingsManager.Save("LastPowerMode", (int)nextProfile);
                    SettingsManager.Save(acDcKey, (int)nextProfile);
                    ShowProfileOsd(nextProfile);

                    if (AcerWmiManager.FansLockedForMode(nextProfile))
                    {
                        SettingsManager.Save("LastFanMode", FanProfile.Auto.ToString());
                        await AcerWmiManager.SetFansAsync(FanProfile.Auto).ConfigureAwait(false);
                    }

                    if (SettingsManager.Get("ManageCpuPower", 0) == 1)
                        await CpuPowerManager.ApplyProfileLimitsAsync(nextProfile, isOnline).ConfigureAwait(false);

                    ResetFanRamp();
                    SchedulePostModeReassert(nextProfile, isOnline);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Power: failed to apply {nextProfile}.", ex);
            }
        }
        finally
        {
            _powerGate.Release();
        }

        _ = EvaluateAppProfilesAsync("manual power", userChange: true);
    }

    private void ShowProfileOsd(PowerProfile profile)
    {
        if (_shuttingDown) return;

        var color = ModeColors.For(profile);

        // The hardware awaits use ConfigureAwait(false), so this may run on a worker thread.
        // Marshal through the control whose handle was created on the UI thread; the OSD form
        // itself may not have a handle yet on its first show.
        RunOnUi(() => EnsureOsd()?.ShowProfile(color, profile));
    }

    private void ShowStatusOsd(Color color, string caption, string title)
    {
        if (_shuttingDown) return;
        RunOnUi(() => EnsureOsd()?.ShowStatus(color, caption, title));
    }

    /// <summary>
    /// Mutes every input device, because a call, a game or a recorder can each pick a different
    /// one. The ids changed here are remembered so the next press restores exactly those and leaves
    /// a device the user had already muted alone. The OSD is the only confirmation: the state lives
    /// in Windows, not in Nitrous.
    /// </summary>
    private void ToggleMicrophoneMute()
    {
        if (_shuttingDown) return;

        var devices = MicrophoneManager.Enumerate();
        if (devices.Count == 0)
        {
            ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("MICROPHONES"), Loc.T("NO INPUT DEVICE"));
            return;
        }

        var live = devices.Where(device => !device.Muted).ToList();
        if (live.Count > 0)
        {
            var muted = 0;
            foreach (var device in live)
            {
                if (!MicrophoneManager.SetMute(device.Id, true)) continue;
                MicMutedByHotkey.Add(device.Id);
                muted++;
            }

            if (muted == 0)
            {
                ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("MICROPHONES"), Loc.T("COULD NOT CHANGE"));
                return;
            }

            Logger.Info($"Microphone: muted {muted} input(s) from the hotkey " +
                        $"({string.Join(", ", live.Take(muted).Select(device => device.Name))}).");
            ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("MICROPHONES"),
                muted > 1 ? Loc.F("MUTED ({0})", muted) : Loc.T("MUTED"));
            return;
        }

        // With no snapshot (a tray that restarted while everything was muted) every muted input is
        // restored, which is the only reading of "unmute" that leaves the machine usable.
        var restored = 0;
        foreach (var device in devices)
        {
            var ours = MicMutedByHotkey.Count > 0 ? MicMutedByHotkey.Contains(device.Id) : device.Muted;
            if (!ours || !MicrophoneManager.SetMute(device.Id, false)) continue;
            restored++;
        }

        MicMutedByHotkey.Clear();
        if (restored == 0)
        {
            ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("MICROPHONES"), Loc.T("COULD NOT CHANGE"));
            return;
        }

        Logger.Info($"Microphone: restored {restored} input(s) from the hotkey.");
        ShowStatusOsd(Color.FromArgb(167, 139, 250), Loc.T("MICROPHONES"), Loc.T("LIVE"));
    }

    private async Task CycleFanModeAsync()
    {
        if (_shuttingDown) return;

        var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        var current = GetActiveFan(isOnline);
        var next = current switch
        {
            FanProfile.Auto => FanProfile.Max,
            FanProfile.Max => FanProfile.Medium,
            FanProfile.Medium => FanProfile.Auto,
            _ => FanProfile.Auto
        };

        SettingsManager.Save("LastFanMode", next.ToString());
        SettingsManager.Save(isOnline ? "LastAcFanMode" : "LastDcFanMode", next.ToString());

        var curve = SettingsManager.Get("IsCurveModeEnabled", 0) == 1;
        var title = next switch
        {
            FanProfile.Auto => Loc.T("AUTO"),
            FanProfile.Max => Loc.T("MAX"),
            FanProfile.Medium => curve ? Loc.T("CUSTOM (CURVE)") : Loc.T("CUSTOM (FIXED)"),
            _ => Loc.T(next.ToString()).ToUpperInvariant()
        };

        ShowStatusOsd(Color.FromArgb(255, 159, 10), Loc.T("FAN MODE"), title);

        try
        {
            if (_appFanOwned)
            {
                // ApplyPowerSettingsAsync would read the rule's fan back and undo the manual
                // choice; apply this one directly so the override is what the hardware holds.
                await ApplyAppRuleFanAsync(next).ConfigureAwait(false);
            }
            else
            {
                await ApplyPowerSettingsAsync(isStartup: false, force: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Fans: the hotkey cycle failed.", ex);
        }

        _ = EvaluateAppProfilesAsync("manual fan", userChange: true);
    }

    /// <summary>
    /// One key per source. Pressing the active source turns sync off; pressing the other source
    /// switches to it and turns it on.
    /// </summary>
    private void ToggleLightingSync(string source)
    {
        if (_shuttingDown) return;

        var on = SyncOn();
        var current = SettingsManager.Get("KbSyncSource", LightingSync.SourceScreen);
        var same = string.Equals(current, source, StringComparison.OrdinalIgnoreCase);
        var enable = !on || !same;

        SettingsManager.Save("KbSyncEnabled", enable ? 1 : 0);
        if (enable) SettingsManager.Save("KbSyncSource", source);

        var label = string.Equals(source, LightingSync.SourceScreen, StringComparison.Ordinal)
            ? Loc.T("SCREEN")
            : Loc.T("SOUND");
        ShowStatusOsd(Color.FromArgb(167, 139, 250), Loc.T("LIGHTING SYNC"),
            Loc.F("{0} {1}", label, Loc.T(enable ? "ON" : "OFF")));

        // Start/Stop joins the previous worker, so keep that off the hotkey's UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                if (!enable)
                {
                    LightingSync.Stop(restorePreset: true);
                    return;
                }

                LightingSync.Start(source);
                if (LightingSync.IsRunning) return;

                SettingsManager.Save("KbSyncEnabled", 0);
                ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("LIGHTING SYNC"), Loc.T("UNAVAILABLE"));
            }
            catch (Exception ex)
            {
                Logger.Warn("Lighting sync: the hotkey toggle failed.", ex);
            }
        });
    }

    private void CycleLightingEffect()
    {
        if (_shuttingDown) return;

        if (!LightingZoned())
        {
            ShowStatusOsd(Color.FromArgb(255, 69, 58), Loc.T("LIGHTING"), Loc.T("NOT AVAILABLE"));
            return;
        }

        if (SyncOn())
        {
            ShowStatusOsd(Color.FromArgb(167, 139, 250), Loc.T("LIGHTING"), Loc.T("SYNC IS ON"));
            return;
        }

        var area = string.Equals(SettingsManager.Get("KbLightingSource", "Global"), "Area",
            StringComparison.OrdinalIgnoreCase);

        string caption;
        string name;

        if (area)
        {
            var dynamic = string.Equals(SettingsManager.Get("KbStyle", "Static"), "Dynamic",
                StringComparison.OrdinalIgnoreCase);
            var current = AcerKeyboard.ParseEffect(SettingsManager.Get("KbEffect", "Breathing"));
            var cycle = DynamicEffectCycle.Where(entry => KeyboardLighting.SupportsEffect(entry.Effect)).ToArray();
            var index = Array.FindIndex(cycle, entry => entry.Effect == current);
            var next = dynamic
                ? (index + 1 + cycle.Length) % cycle.Length
                : index >= 0 ? index : 0;

            name = cycle[next].Name;
            SettingsManager.Save("KbStyle", "Dynamic");
            SettingsManager.Save("KbEffect", name);
            caption = Loc.T("AREA EFFECT");
        }
        else
        {
            var current = AcerKeyboard.ParseEffect(SettingsManager.Get("KbGlobal_Effect", "Static"));
            var cycle = GlobalEffectCycle.Where(entry => KeyboardLighting.SupportsEffect(entry.Effect)).ToArray();
            var index = Array.FindIndex(cycle, entry => entry.Effect == current);
            var next = (index + 1 + cycle.Length) % cycle.Length;

            name = cycle[next].Name;
            SettingsManager.Save("KbGlobal_Effect", name);
            caption = Loc.T("GLOBAL EFFECT");
        }

        SettingsManager.Save("KbLightingSource", area ? "Area" : "Global");
        ShowStatusOsd(Color.FromArgb(167, 139, 250), caption, Loc.T(name).ToUpperInvariant());

        _ = Task.Run(() => LightingSync.ReapplySavedPreset());
    }

    private OsdForm? EnsureOsd()
    {
        if (_shuttingDown) return null;
        if (_osd != null) return _osd;

        // The form owns a WinForms timer, so it must be created on the tray/UI thread.
        if (_uiInvoker.InvokeRequired)
        {
            OsdForm? created = null;
            try { _uiInvoker.Invoke((Action)(() => created = EnsureOsd())); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            return created;
        }

        try
        {
            _osd = new OsdForm();
            return _osd;
        }
        catch (Exception ex)
        {
            Logger.Warn("OSD: could not create the overlay window.", ex);
            return null;
        }
    }

    private void ToggleMonitorOverlayFromTray()
    {
        if (_shuttingDown) return;

        var enabled = !MonitorOverlayPreferences.Enabled;
        MonitorOverlayPreferences.Enabled = enabled;
        Logger.Info($"Overlay: {(enabled ? "enabled" : "disabled")} from tray menu.");
        ReconcileMonitorOverlay();
    }

    private void ToggleMonitorOverlayFromHotkey()
    {
        if (_shuttingDown) return;

        var enabled = !MonitorOverlayPreferences.Enabled;
        MonitorOverlayPreferences.Enabled = enabled;
        Logger.Info($"Overlay: {(enabled ? "enabled" : "disabled")} by hotkey.");
        ReconcileMonitorOverlay();
        ShowStatusOsd(AccentColor(), Loc.T("HARDWARE OVERLAY"), Loc.T(enabled ? "ON" : "OFF"));
    }

    private void ReconcileMonitorOverlay()
    {
        if (_shuttingDown)
        {
            StopMonitorOverlay();
            return;
        }

        var config = MonitorOverlayPreferences.CurrentConfig();
        var deepGpu = SettingsManager.Get("DeepGpuTelemetry", 1) == 1;
        if (!config.Enabled)
        {
            StopMonitorOverlay();
            RunOnUi(() =>
            {
                if (_monitorOverlay is { } form)
                {
                    _monitorOverlay = null;
                    SafeDispose(form, "hardware overlay");
                }
            });
            return;
        }

        CancellationToken token;
        var shouldSampleNow = false;
        var hasCachedSnapshot = false;

        lock (_overlayGate)
        {
            if (_shuttingDown) return;

            var hadFrameMetrics = _hasOverlayConfig && (_overlayConfig.Metrics & MonitorMetric.FrameMetrics) != 0;
            var frameMetrics = (config.Metrics & MonitorMetric.FrameMetrics) != 0;
            _overlayConfig = config;
            _hasOverlayConfig = true;
            _overlayDeepGpu = deepGpu;
            if (hadFrameMetrics != frameMetrics)
                _lastOverlaySnapshot = _lastOverlaySnapshot with { FrameRate = default };
            _overlaySampler.SetFrameMetricsEnabled(frameMetrics);

            if (_overlayCts is null || _overlayCts.IsCancellationRequested || _overlayIntervalMs != config.IntervalMs ||
                hadFrameMetrics != frameMetrics)
            {
                try { _overlayCts?.Cancel(); } catch { }
                _overlayCts?.Dispose();
                _overlayCts = CancellationTokenSource.CreateLinkedTokenSource(_engineCts.Token);
                _overlayIntervalMs = config.IntervalMs;
                _lastOverlayMetrics = config.Metrics;
                token = _overlayCts.Token;
                _ = Task.Run(() => RunMonitorOverlayLoopAsync(config.IntervalMs, token), token);
                if (frameMetrics)
                    _ = Task.Run(() => RunFrameOverlayLoopAsync(token), token);
            }
            else
            {
                token = _overlayCts.Token;
                hasCachedSnapshot = _hasOverlaySnapshot;

                if (_lastOverlayMetrics != config.Metrics)
                {
                    _lastOverlayMetrics = config.Metrics;
                    shouldSampleNow = true;
                }
            }
        }

        if (hasCachedSnapshot)
        {
            RunOnUi(() =>
            {
                _monitorOverlay?.RefreshStyle();
                UpdateMonitorOverlayOnUi();
            });
        }

        if (shouldSampleNow)
            _ = SampleOverlayOnceAsync(token);
    }

    private void StopMonitorOverlay()
    {
        lock (_overlayGate)
        {
            try { _overlayCts?.Cancel(); } catch { }
            _overlayCts?.Dispose();
            _overlayCts = null;
            _overlayIntervalMs = 0;
            _hasOverlayConfig = false;
            _hasOverlaySnapshot = false;
            _lastOverlaySnapshot = default;
            _overlaySampler.Reset();
        }
    }

    private async Task RunMonitorOverlayLoopAsync(int intervalMs, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
        try
        {
            await SampleOverlayOnceAsync(token).ConfigureAwait(false);
            while (!token.IsCancellationRequested)
            {
                await timer.WaitForNextTickAsync(token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _shuttingDown) break;
                await SampleOverlayOnceAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SampleOverlayOnceAsync(CancellationToken token)
    {
        var entered = false;
        try
        {
            await _overlaySampleGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;

            MonitorOverlayConfig config;
            bool deepGpu;
            lock (_overlayGate)
            {
                config = _hasOverlayConfig ? _overlayConfig : MonitorOverlayPreferences.CurrentConfig();
                deepGpu = _hasOverlayConfig ? _overlayDeepGpu : SettingsManager.Get("DeepGpuTelemetry", 1) == 1;
            }

            if (!config.Enabled || token.IsCancellationRequested || _shuttingDown)
                return;

            var isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var profile = GetActivePowerProfile(isOnline);
            var snapshot = await _overlaySampler.SampleAsync(config.Metrics, _gpuManager, profile, token, deepGpu)
                .ConfigureAwait(false);

            if (snapshot.CpuTemp > 0) RecordCpuTemp(snapshot.CpuTemp);

            if (token.IsCancellationRequested || _shuttingDown)
                return;

            lock (_overlayGate)
            {
                if (token.IsCancellationRequested || !_hasOverlayConfig) return;
                // The fast frame loop owns the frame values. A slower hardware poll must not
                // overwrite them with old values or force hardware providers to poll faster.
                _lastOverlaySnapshot = snapshot with { FrameRate = _lastOverlaySnapshot.FrameRate };
                _hasOverlaySnapshot = true;
            }

            RunOnUi(UpdateMonitorOverlayOnUi);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn("Overlay: telemetry sample failed.", ex);
        }
        finally
        {
            if (entered) _overlaySampleGate.Release();
        }
    }

    private async Task RunFrameOverlayLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(FrameRateMonitor.RefreshIntervalMs));
        try
        {
            do
            {
                if (token.IsCancellationRequested || _shuttingDown) return;
                MonitorMetric metrics;
                lock (_overlayGate)
                {
                    if (!_hasOverlayConfig || token.IsCancellationRequested) return;
                    metrics = _overlayConfig.Metrics;
                }
                if ((metrics & MonitorMetric.FrameMetrics) == 0) return;

                var frame = _overlaySampler.ReadFrameMetrics(metrics);
                bool redraw;
                lock (_overlayGate)
                {
                    if (token.IsCancellationRequested || !_hasOverlayConfig ||
                        (_overlayConfig.Metrics & MonitorMetric.FrameMetrics) == 0) return;
                    redraw = _hasOverlaySnapshot && frame != _lastOverlaySnapshot.FrameRate;
                    _lastOverlaySnapshot = _lastOverlaySnapshot with { FrameRate = frame };
                }
                if (redraw) RunOnUi(UpdateMonitorOverlayOnUi);
            }
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn("Overlay FPS: frame refresh failed.", ex);
        }
    }

    private void UpdateMonitorOverlayOnUi()
    {
        OverlayTelemetrySnapshot snapshot;
        MonitorOverlayConfig config;
        lock (_overlayGate)
        {
            if (_shuttingDown || !_hasOverlayConfig || !_hasOverlaySnapshot) return;
            snapshot = _lastOverlaySnapshot;
            config = _overlayConfig;
        }
        if (!config.Enabled) return;
        _monitorOverlay ??= new HardwareOverlayForm();
        _monitorOverlay.UpdateTelemetry(in snapshot, in config);
    }

    private void RunOnUi(Action action)
    {
        try
        {
            if (_uiInvoker.IsDisposed) return;

            if (_uiInvoker.InvokeRequired)
            {
                _uiInvoker.BeginInvoke(action);
                return;
            }
        }
        catch (ObjectDisposedException) { return; }
        catch (InvalidOperationException) { return; }

        action();
    }

    private void StartBackgroundEngine()
    {
        // Hotkey changes arrive immediately from the dashboard through a named event. The
        // two-second registry poll below stays as a fallback (for example if the dashboard was
        // started before this tray instance). Registration is marshaled to the tray thread that
        // owns the hidden message window.
        Task.Run(() =>
        {
            var handles = new WaitHandle[]
            {
                _hotkeyChanged, _showDashboard, _engineCts.Token.WaitHandle
            };

            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    var signalled = WaitHandle.WaitAny(handles);
                    if (signalled == 0)
                    {
                        RunOnUi(ReloadHotkeys);
                        continue;
                    }

                    if (signalled == 1)
                    {
                        // A second launch asked for the window: open it instead of letting that
                        // process exit into nothing.
                        RunOnUi(ShowDashboard);
                        continue;
                    }

                    break;
                }
            }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
        });

        // Tray-visible appearance choices (icon style, colours, accent) wake the icon at once;
        // the refresh and overlay reconcile loops below remain the fallback if no signal arrives.
        Task.Run(() =>
        {
            var handles = new WaitHandle[] { _appearanceChanged, _engineCts.Token.WaitHandle };

            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    if (WaitHandle.WaitAny(handles) != 0) break;
                    var (cpuTemp, gpuTemp) = ReadTrayTemperaturesOffUi();
                    RunOnUi(() =>
                    {
                        RefreshTrayIcon(cpuTemp, gpuTemp);
                        ReconcileMonitorOverlay();
                    });
                }
            }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
        });

        // Fan curve changes wake the engine immediately and reset ramp/smoother state so a saved
        // edit takes effect without waiting for the next timer tick or hold period.
        Task.Run(() =>
        {
            var handles = new WaitHandle[] { _fanCurveChanged, _engineCts.Token.WaitHandle };

            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    if (WaitHandle.WaitAny(handles) != 0) break;
                    Interlocked.Exchange(ref _curveReloadRequested, 1);
                    if (_fanEngineWake.CurrentCount == 0)
                    {
                        try { _fanEngineWake.Release(); }
                        catch (SemaphoreFullException) { }
                        catch (ObjectDisposedException) { break; }
                    }
                }
            }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
        });

        ReconcileMonitorOverlay();

        // Fan curve engine.
        Task.Run(async () =>
        {
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        if (Interlocked.Exchange(ref _curveReloadRequested, 0) == 1)
                            ResetFanRamp();

                        SyncTelemetryHistory();
                        // The dashboard is a separate process. Pick up hotkey edits without
                        // requiring a restart of the background engine.
                        // The dashboard writes the preference; this thread holds the request. Only a
                        // change is marshalled, so a steady setting costs one registry read per tick.
                        var keepAwake = SettingsManager.Get("KeepAwake", 0) == 1;
                        if (keepAwake != _keepAwakeWanted)
                        {
                            _keepAwakeWanted = keepAwake;
                            RunOnUi(() => KeepAwake.Apply(keepAwake));
                        }

                        var cycleHotkey = SettingsManager.Get("Hotkey_CyclePower", "");
                        var dashboardHotkey = SettingsManager.Get("Hotkey_Dashboard", "");
                        if (!string.Equals(cycleHotkey, _registeredCycleHotkey, StringComparison.Ordinal) ||
                            !string.Equals(dashboardHotkey, _registeredDashboardHotkey, StringComparison.Ordinal))
                        {
                            RunOnUi(ReloadHotkeys);
                        }

                        var currentFanMode = SettingsManager.Get("LastFanMode", "Auto");
                        var isCurveEnabled = SettingsManager.Get("IsCurveModeEnabled", 0) == 1;
                        var isOnlineNow = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                        var activeMode = GetActivePowerProfile(isOnlineNow);

                        if (string.Equals(currentFanMode, FanProfile.Medium.ToString(), StringComparison.OrdinalIgnoreCase) &&
                            isCurveEnabled &&
                            !AcerWmiManager.FansLockedForMode(activeMode))
                        {
                            // Yield to an active acoustic audition lease from the curve editor.
                            if (FanCurveAudition.IsActive(DateTime.UtcNow))
                            {
                                ResetFanRamp();
                            }
                            else
                            {
                                var telemetry = AcerWmiManager.GetSystemTelemetry();
                                RecordCpuTemp(telemetry.CpuTemp);
                                var effectiveGpuTemp = telemetry.GpuTemp;
                                var deepTelemetry = SettingsManager.Get("DeepGpuTelemetry", 1) == 1;

                                if (effectiveGpuTemp == 0 && deepTelemetry && !GpuPowerState.IsAsleep && _gpuManager.IsGpuAwake)
                                {
                                    // Only ask NVML while Windows reports the device as powered. The
                                    // Acer EC returns 0 for an idle dGPU, and waking it every two
                                    // seconds just for a fan curve is not worth the battery.
                                    var smi = await _gpuManager.GetNvmlTelemetryAsync(_engineCts.Token);
                                    if (smi.CoreTemp > 0) effectiveGpuTemp = smi.CoreTemp;
                                }

                                var pName = activeMode.ToString();

                                var cpuCurve = FanCurveHelper.LoadCurveFromRegistry(
                                    $"CpuCurve_{pName}", FanCurveHelper.GetDefaultCpuCurve(activeMode));
                                var gpuCurve = FanCurveHelper.LoadCurveFromRegistry(
                                    $"GpuCurve_{pName}", FanCurveHelper.GetDefaultGpuCurve(activeMode));

                                var now = DateTime.UtcNow;
                                var responseWindow = FanCurveResponse.WindowFor(
                                    SettingsManager.Get(FanCurveResponse.SettingKey, FanCurveResponse.Instant));
                                var smoothedCpuTemp = _cpuTempSmoother.Sample(telemetry.CpuTemp, responseWindow, now);
                                var smoothedGpuTemp = effectiveGpuTemp > 0
                                    ? _gpuTempSmoother.Sample(effectiveGpuTemp, responseWindow, now)
                                    : 0;
                                if (effectiveGpuTemp <= 0)
                                    _gpuTempSmoother.Reset();

                                var targetCpuSpeed = FanSafety.Clamp(
                                    FanCurveHelper.InterpolateSpeed(cpuCurve, smoothedCpuTemp));

                                var sleepPolicy = SettingsManager.Get(GpuSleepFanPolicy.SettingKey, GpuSleepFanPolicy.FollowCpu);
                                var sleepFixedSpeed = SettingsManager.Get(GpuSleepFanPolicy.FixedSpeedSettingKey, GpuSleepFanPolicy.DefaultFixedSpeed);
                                var (targetGpuSpeed, gpuRampTemp) = GpuSleepFanPolicy.ResolveGpuTarget(
                                    smoothedGpuTemp,
                                    Math.Max(telemetry.CpuTemp, smoothedCpuTemp),
                                    targetCpuSpeed,
                                    gpuCurve,
                                    sleepPolicy,
                                    sleepFixedSpeed);

                                // Rise at once, fall gradually. Raw silicon temperature always drives
                                // the >= 90 C ramp-down override.
                                var rampPerSecond = FanRamp.PerSecondFor(
                                    SettingsManager.Get("FanRampDown", FanRamp.Balanced));
                                var cpuRampTemp = Math.Max(telemetry.CpuTemp, smoothedCpuTemp);
                                var effectiveGpuRampTemp = effectiveGpuTemp > 0
                                    ? Math.Max(effectiveGpuTemp, smoothedGpuTemp)
                                    : gpuRampTemp;

                                var cpuSpeed = _cpuRamp.Next(
                                    targetCpuSpeed, cpuRampTemp,
                                    rampPerSecond, FanEngineTick, FanRamp.Hold, now);
                                var gpuSpeed = _gpuRamp.Next(
                                    targetGpuSpeed, effectiveGpuRampTemp,
                                    rampPerSecond, FanEngineTick, FanRamp.Hold, now);

                                if (cpuSpeed != _lastAppliedCpuSpeed || gpuSpeed != _lastAppliedGpuSpeed)
                                {
                                    if (await AcerWmiManager.SetCustomFansAsync(cpuSpeed, gpuSpeed))
                                    {
                                        _lastAppliedCpuSpeed = cpuSpeed;
                                        _lastAppliedGpuSpeed = gpuSpeed;
                                    }
                                    else
                                    {
                                        // Retry on the next tick instead of treating a failed WMI write
                                        // as applied and leaving the fans stuck at the old speed.
                                        _lastAppliedCpuSpeed = _lastAppliedGpuSpeed = -1;
                                    }
                                }
                            }
                        }
                        else
                        {
                            // Re-arm the next time the user enters curve mode.
                            ResetFanRamp();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Fan engine: iteration failed.", ex);
                    }

                    await _fanEngineWake.WaitAsync(FanEngineTick, _engineCts.Token);
                }
            }
            catch (OperationCanceledException) { }
        });

        // Lighting sync: a software effect that rewrites the zones from the screen or the audio
        // meter. It lives here, not in the dashboard, because the dashboard may be closed. The
        // dashboard only writes KbSyncEnabled/KbSyncSource.
        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        var enabledValue = SettingsManager.Get("KbSyncEnabled", -1);
                        var enabled = enabledValue >= 0
                            ? enabledValue == 1
                            : SettingsManager.Get("KbScreenSync", 0) == 1;

                        if (enabled)
                            LightingSync.Start(SettingsManager.Get("KbSyncSource", LightingSync.SourceScreen));
                        else
                            LightingSync.Stop(restorePreset: true);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Lighting sync: supervisor tick failed.", ex);
                    }

                    await timer.WaitForNextTickAsync(_engineCts.Token);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                LightingSync.Stop();
            }
        });

        // Tray icon and tooltip. The choice is written by the dashboard, so it is re-read on a
        // timer; only the temperature style touches WMI, and only while it is selected.
        Task.Run(async () =>
        {
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(UiPreferences.TrayRefreshSeconds), _engineCts.Token);
                    if (_shuttingDown) break;

                    try
                    {
                        var (cpuTemp, gpuTemp) = ReadTrayTemperaturesOffUi();
                        RunOnUi(() => RefreshTrayIcon(cpuTemp, gpuTemp));
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        Logger.Warn("Tray icon: refresh failed.", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

        // Overlay reconcile fallback when no appearance signal arrives.
        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    await timer.WaitForNextTickAsync(_engineCts.Token);
                    if (_shuttingDown) break;

                    try
                    {
                        RunOnUi(ReconcileMonitorOverlay);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        Logger.Warn("Overlay: reconcile failed.", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

        // GPU OC watchdog. This repairs the offsets after a driver reset, sleep/resume, or
        // another tool clearing P0 — the "randomly resets to 0" report.
        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    await timer.WaitForNextTickAsync(_engineCts.Token);

                    try
                    {
                        var profile = NvidiaGpuManager.TuningProfile();
                        if (_shuttingDown) break;

                        WhisperMode.ReleaseStaleForMode(
                            GetActivePowerProfile(SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online),
                            gpuAwake: !GpuPowerState.IsAsleep);
                        if (GpuPowerState.IsAsleep) continue;

                        if (!await _gpuManager.EnsureClocksAppliedAsync(profile))
                        {
                            // A sleeping dGPU is expected on battery: the probe is skipped
                            // without waking it, so there is nothing to warn about.
                            if (!_gpuManager.IsGpuSleeping &&
                                DateTime.UtcNow - _lastOcWatchdogLog > TimeSpan.FromMinutes(5))
                            {
                                Logger.Warn($"GPU OC: watchdog could not verify/apply {profile} offsets.");
                                _lastOcWatchdogLog = DateTime.UtcNow;
                            }
                        }

                        // A scene saved while the dGPU was in D3 could not write its thermal target
                        // or clock cap (NVAPI refuses on a sleeping GPU); only the profile holds
                        // them. Re-assert here, where the watchdog runs only when the GPU is awake.
                        if (GpuPowerState.IsAsleep) continue;
                        GpuThermalTarget.Reassert(profile);
                        if (GpuPowerState.IsAsleep) continue;
                        GpuClockLimit.Reassert(profile);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (DateTime.UtcNow - _lastOcWatchdogLog > TimeSpan.FromMinutes(5))
                        {
                            Logger.Warn("GPU OC: watchdog failed.", ex);
                            _lastOcWatchdogLog = DateTime.UtcNow;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

        // App profiles: WMI process start/stop events, with a polling fallback only when WMI
        // refuses the subscription. No periodic process scan in the normal path.
        StartAppProfileEngine();

        StartMicrophoneGuard();

        StartSceneWatcher();
    }

    /// <summary>
    /// Holds the input level the user pinned in the microphone card. Nothing in Windows restores
    /// that value once another program writes it - a call app with automatic gain, a device switch,
    /// an APO reload - so the tray watches it and puts it back. Each correction is logged with the
    /// value it found, which is also the evidence for what moved it.
    /// </summary>
    private void StartMicrophoneGuard()
    {
        Task.Run(async () =>
        {
            // Core Audio pushes every level, mute and device change; nothing here polls the audio
            // stack. The timer at the bottom is the fallback for a notification the API did not
            // deliver (a device that arrived while the machine was asleep, for example).
            try
            {
                MicrophoneManager.MigrateLegacyPin();
                _microphoneWatcher = new MicrophoneWatcher();
                _microphoneWatcher.Changed += OnMicrophoneChanged;
                _microphoneWatcher.Sync();

                Logger.Info(_microphoneWatcher.HasVolumeSubscriptions
                    ? "Microphone: listening for level changes on the input devices."
                    : "Microphone: the input devices do not report changes; using the fallback poll.");
            }
            catch (Exception ex)
            {
                Logger.Warn("Microphone: live change notifications are unavailable; using the fallback poll.", ex);
            }

            ReconcileMicrophone("startup");

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
            try
            {
                while (!_engineCts.Token.IsCancellationRequested)
                {
                    await timer.WaitForNextTickAsync(_engineCts.Token);

                    try
                    {
                        ReconcileMicrophone("fallback");
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Microphone: the level guard failed.", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void OnMicrophoneChanged()
    {
        if (_shuttingDown) return;
        if (Interlocked.Exchange(ref _micReconcilePending, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                // A mute next to a device switch arrives as two events; reconcile once they settle.
                await Task.Delay(120);
                ReconcileMicrophone("change");
            }
            catch (Exception ex)
            {
                Logger.Warn("Microphone: the level guard failed.", ex);
            }
            finally
            {
                Volatile.Write(ref _micReconcilePending, 0);
            }
        });
    }

    /// <summary>
    /// Puts every pinned level back where the user left it. Nothing in Windows does that once
    /// another program writes the value, and the write is logged so a "my mic keeps dropping"
    /// report arrives with the clock times of the drops.
    /// </summary>
    private void ReconcileMicrophone(string reason)
    {
        var pins = MicrophoneManager.Pins;
        if (pins.Count == 0) return;

        foreach (var pin in pins)
        {
            var state = MicrophoneManager.Read(pin.Id);
            if (state is null) continue;
            if (Math.Abs(state.Level - pin.Level) <= MicrophoneManager.KeepTolerance) continue;

            var was = state.Level;
            if (!MicrophoneManager.SetLevel(pin.Id, pin.Level)) continue;

            // The same value coming back within a minute is one fight, not thirty log lines.
            lock (_micLogGate)
            {
                if (_micRestoreLog.TryGetValue(pin.Id, out var last) &&
                    Math.Abs(last.From - was) <= MicrophoneManager.KeepTolerance &&
                    DateTime.UtcNow - last.At < TimeSpan.FromMinutes(1))
                {
                    continue;
                }

                _micRestoreLog[pin.Id] = (was, DateTime.UtcNow);
            }

            Logger.Info($"Microphone: {state.Name} was at {was * 100:0}%; put back to " +
                        $"{pin.Level * 100:0}% ({reason}).");
        }
    }
    private void SyncTelemetryHistory()
    {
        try
        {
            var wanted = SettingsManager.Get("TrayTelemetryHistory", 0) == 1;
            lock (_telemetryHistoryGate)
            {
                if (wanted && _telemetryHistory is null)
                {
                    var collector = new TelemetryHistoryCollector(
                        _gpuManager,
                        () => GetActivePowerProfile(SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online));
                    collector.Start(_engineCts.Token);
                    _telemetryHistory = collector;
                    _telemetryHistoryStartFailureLogged = false;
                    Logger.Info("Telemetry history: tray collection enabled.");
                }
                else if (!wanted && _telemetryHistory is not null)
                {
                    var collector = _telemetryHistory;
                    _telemetryHistory = null;
                    collector.Dispose();
                    _telemetryHistoryStartFailureLogged = false;
                    Logger.Info("Telemetry history: tray collection disabled.");
                }
                else
                {
                    _telemetryHistoryStartFailureLogged = false;
                }
            }
        }
        catch (Exception ex)
        {
            if (!_telemetryHistoryStartFailureLogged)
            {
                _telemetryHistoryStartFailureLogged = true;
                try { Logger.Warn("Telemetry history: tray collection failed to sync.", ex); } catch { }
            }
        }
    }

    private void CleanupResources(bool killUiProcesses, int excludeProcessId = -1)
    {
        if (Interlocked.Exchange(ref _cleanupStarted, 1) != 0) return;

        _shuttingDown = true;
        _engineCts.Cancel();
        lock (_telemetryHistoryGate)
        {
            var collector = _telemetryHistory;
            _telemetryHistory = null;
            SafeDispose(collector, "telemetry history");
        }
        SafeDispose(_microphoneWatcher, "microphone watcher");
        _microphoneWatcher = null;
        LightingSync.Stop();
        FirmwareEvents.Stop();
        if (_batteryWatcher is not null)
        {
            _batteryWatcher.BatteryChanged -= OnBatteryPowerChanged;
            _batteryWatcher.Dispose();
            _batteryWatcher = null;
        }
        FirmwareEvents.TouchpadChanged -= OnTouchpadChanged;
        _nitroHook.WindowsKeyLockPressed -= OnWindowsKeyLockPressed;
        _nitroHook.ModeKeyPressed -= OnHidModeKeyPressed;
        _nitroHook.Dispose();
        SystemEvents.PowerModeChanged -= OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        // Close the dashboard before restoring the CPU. The dashboard is a separate process
        // and could otherwise write its managed CPU values again after our restore. Never do
        // this for an update: the updater has already started the replacement Nitrous process,
        // and killing every Nitrous process here would kill it before it can take over.
        if (killUiProcesses)
            KillOtherInstances(excludeProcessId);

        // Wait for an in-flight hardware apply so it cannot re-apply CPU limits after the
        // restore below. Then restore the exact original processor state synchronously.
        var gateAcquired = _powerGate.Wait(TimeSpan.FromSeconds(10));
        if (!gateAcquired)
            Logger.Warn("Shutdown: timed out waiting for an in-flight hardware apply.");

        try
        {
            CpuPowerManager.RestoreOriginalSynchronously();
        }
        catch (Exception ex)
        {
            Logger.Warn("Shutdown: CPU power restore failed.", ex);
        }
        finally
        {
            if (gateAcquired) _powerGate.Release();
        }

        trayIcon.Visible = false;
        SafeDispose(trayIcon, "tray icon");
        SafeDispose(_generatedIcon, "generated tray icon");
        gpuTrayIcon.Visible = false;
        SafeDispose(gpuTrayIcon, "gpu tray icon");
        SafeDispose(_generatedGpuIcon, "generated gpu tray icon");

        lock (_dashboardGate)
        {
            _dashboardProcess?.Dispose();
            _dashboardProcess = null;
        }

        SafeDispose(_hotkeys, "hotkey registration");
        SafeDispose(_hotkeyChanged, "hotkey change event");
        SafeDispose(_appearanceChanged, "appearance change event");
        SafeDispose(_fanCurveChanged, "fan curve change event");
        SafeDispose(_fanEngineWake, "fan engine wake");
        SafeDispose(_appProfileChanged, "app profile change event");
        SafeDispose(_showDashboard, "show dashboard event");
        SafeDispose(_processWatcher, "process event watcher");
        SafeDispose(_osd, "on-screen display");
        StopMonitorOverlay();
        SafeDispose(_overlaySampleGate, "overlay sample gate");
        SafeDispose(_monitorOverlay, "hardware overlay");
        _monitorOverlay = null;
        SafeDispose(_overlaySampler, "overlay sampler");
        SafeDispose(_uiInvoker, "UI invoker");
        SafeDispose(_gpuManager, "GPU manager");
        SafeDispose(_engineCts, "engine cancellation source");
        SafeDispose(_powerGate, "power gate");
        PawnIo.CloseAll();
    }

    /// <summary>
    /// Disposes one shutdown resource, and never lets a failure escape. After the updater has
    /// renamed the running bundle, anything this process had not loaded yet can no longer be
    /// resolved - which is exactly how shutdown used to die on GPU clock management being off.
    /// </summary>
    private static void SafeDispose(IDisposable? resource, string what)
    {
        try
        {
            resource?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Shutdown: could not dispose the {what}.", ex);
        }
    }

    internal static void KillOtherInstances(int excludeProcessId = -1)
    {
        try
        {
            var current = Process.GetCurrentProcess();
            var pName = current.ProcessName;
            var currentId = current.Id;
            current.Dispose();

            foreach (var p in Process.GetProcessesByName(pName))
            {
                try
                {
                    if (p.Id != currentId && p.Id != excludeProcessId) p.Kill();
                }
                finally
                {
                    p.Dispose();
                }
            }

            // Give a killed dashboard a moment to release its named powercfg mutex before the
            // restore below tries to acquire it.
            Thread.Sleep(150);
        }
        catch { }
    }

    private void Restart(object? sender, EventArgs e)
    {
        // Start the replacement before cleanup: cleanup sets _shuttingDown and tears the tray
        // down, so a start failure after it would leave an invisible zombie holding the
        // single-instance mutex. The old process still owns the mutex until it exits, so the
        // new instance runs with --updated and waits for us instead of silently quitting.
        Process? replacement;
        try
        {
            replacement = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--updated") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Never exit into nothing: cleanup has not run, so this instance is still alive.
            Logger.Error("Restart: could not start the new instance; staying open.", ex);
            ExplainMissingExecutable();
            return;
        }

        try
        {
            // Exclude the replacement (same process name) from the kill sweep below.
            CleanupResources(killUiProcesses: true, excludeProcessId: replacement?.Id ?? -1);
        }
        catch (Exception ex)
        {
            // Same reasoning as ExitCore: a failed teardown must not cancel the restart.
            Logger.Warn("Restart: cleanup failed; exiting anyway.", ex);
        }
        finally
        {
            replacement?.Dispose();
        }

        Application.Exit();
    }

    private void Exit(object? sender, EventArgs e) => ExitCore(killUiProcesses: true);

    private void ExitCore(bool killUiProcesses)
    {
        try
        {
            CleanupResources(killUiProcesses);
        }
        catch (Exception ex)
        {
            // Exiting matters more than a tidy teardown. This process holds the single-instance
            // mutex, and after an update the replacement waits on it: staying alive is what left
            // Nitrous sitting in Task Manager with no tray icon.
            Logger.Error("Shutdown: cleanup failed; exiting anyway.", ex);
        }
        finally
        {
            Application.Exit();
        }
    }
}

