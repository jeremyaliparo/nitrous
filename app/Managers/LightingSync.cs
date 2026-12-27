using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// A software lighting-sync worker with two sources: the primary screen (four column averages into
/// four static zones) and the default audio output (peak level into brightness, one colour).
/// Both write continuously, so the worker runs in the tray process and only while
/// <c>KbSyncEnabled</c> is on. Stopping restores whichever preset was last applied.
/// </summary>
internal static class LightingSync
{
    public const string SourceScreen = "Screen";
    public const string SourceSound = "Sound";
    public const string SoundModePeak = "Peak";
    public const string SoundModeSpectrum = "Spectrum";
    public const string SoundModeBeat = "Beat";
    public const string SoundModeVibe = "Vibe";
    public const string TargetBoth = "Both";
    public const string TargetKeyboard = "Keyboard";

    private const int Columns = 64;
    private const int Rows = 36;
    private const int ZoneCount = AcerKeyboard.ZoneCount;
    private const int ScreenRateMs = 125;
    private const int SoundRateMs = 40;
    private const int PulseRateMs = 40;
    private const int BrightnessSoundRateMs = 20;
    private const int LogoEveryFrames = 4;
    private const int SoundFloorPercent = 0;

    private static readonly object Gate = new();
    private static Thread? _thread;
    private static volatile bool _running;
    private static string _source = SourceScreen;
    private static bool _writeWarned;
    private static bool _silenceNoted;
    private static bool _audioNoted;
    private static int _silentFrames;
    private static bool _logoAvailable = true;
    private static bool _brightnessOnly;
    private static bool _brightnessWarned;
    private static int _brightnessWrites;
    private static int _brightnessFloorMs;
    private static string _diagnostic = "";
    private static int _brightnessFailures;
    private static bool _brightnessUnavailable;
    private static int _lastBrightness = -1;
    private static DateTime _lastBrightnessWrite = DateTime.MinValue;
    private static DateTime _failedAt = DateTime.MinValue;

    // Last frame, for the diagnostics bundle: which output was captured and what came out of it.
    private static string _lastEndpoint = "";
    private static readonly int[] LastBands = new int[ZoneCount];
    private static int _lastPeak;
    private static float _lastRms;
    private static bool _lastFrameWritten;
    private static readonly HashSet<string> LoggedSourceFailures = new(StringComparer.Ordinal);

    public static bool IsRunning => _running;

    public static string Normalize(string? source) =>
        string.Equals(source, SourceSound, StringComparison.OrdinalIgnoreCase) ? SourceSound : SourceScreen;

    public static string NormalizeTarget(string? target) =>
        string.Equals(target, TargetKeyboard, StringComparison.OrdinalIgnoreCase) ? TargetKeyboard : TargetBoth;

    public static void Start(string? source)
    {
        var normalized = Normalize(source);

        lock (Gate)
        {
            if (_running)
            {
                if (string.Equals(_source, normalized, StringComparison.Ordinal)) return;

                // Switching source: stop the old loop without restoring the preset, then start the
                // new one straight away. A brief frame gap is fine; an intermediate preset is not.
                _running = false;
                try { _thread?.Join(1200); } catch { }
            }

            // A failed start leaves the light unowned and the tray retries every half second. Give
            // a device that would not open a cooldown instead of reopening it 120 times a minute.
            if (DateTime.UtcNow - _failedAt < TimeSpan.FromSeconds(10)) return;

            var hasLighting = KeyboardLighting.IsAvailable();

            // The dashboard probes the steps and saves them; the tray reads that list rather than
            // writing levels the firmware refuses.
            AcerWmiManager.LoadKeyboardBrightnessLevels();

            var path = AcerWmiManager.GetKeyboardBacklightPath();
            var hasBrightness = !hasLighting
                && path != AcerWmiManager.KeyboardBacklightPath.None
                && !(path == AcerWmiManager.KeyboardBacklightPath.Wmi
                     && AcerWmiManager.KeyboardBrightnessStepsReduced);

            // A model with no lighting controller can still pulse its backlight with sound. There
            // are no colours to follow, so screen sync is not offered on that path.
            if (!hasLighting && (!hasBrightness || normalized != SourceSound)) return;

            _source = normalized;
            _brightnessOnly = !hasLighting;
        _diagnostic = SettingsManager.Get("KbSyncDiagnostic", "").Trim().ToLowerInvariant();
            _writeWarned = false;
            _brightnessWarned = false;
            _silenceNoted = false;
            _audioNoted = false;
            _silentFrames = 0;
        _brightnessWrites = 0;
        _brightnessFloorMs = 0;
        _brightnessFailures = 0;
        _brightnessUnavailable = false;
            _logoAvailable = true;
            _lastBrightness = -1;
            _lastBrightnessWrite = DateTime.MinValue;
            _running = true;
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = $"Nitrous {normalized.ToLowerInvariant()} sync"
            };
            _thread.Start();
            Logger.Info($"Lighting sync: started ({normalized}).");
        if (_diagnostic is "capture" or "writes")
            Logger.Info($"Lighting sync: diagnostic '{_diagnostic}' - {( _diagnostic == "capture" ? "audio in, no backlight writes" : "backlight writes, no audio")}.");
        }
    }

    public static void Stop(bool restorePreset = true)
    {
        Thread? thread;
        lock (Gate)
        {
            if (!_running) return;
            _running = false;
            thread = _thread;
            _thread = null;
        }

        try { thread?.Join(1500); } catch { }

        if (restorePreset) RestoreSavedPreset();
        WriteSnapshot(force: true);
        Logger.Info(restorePreset
            ? "Lighting sync: stopped."
            : "Lighting sync: suspended for Area.");
    }

    internal static bool ShouldReapplySavedPreset(bool hasLightingController, bool workerRunning) =>
        hasLightingController && !workerRunning;

    internal static bool CanReapplySavedPreset =>
        ShouldReapplySavedPreset(KeyboardLighting.IsAvailable(), _running);

    /// <summary>
    /// Re-applies the saved preset immediately, for a hotkey outside the dashboard. Skipped while a
    /// sync session owns the LEDs, since the worker is writing them every frame anyway. Also skipped
    /// on brightness-only backlights (single-colour, no lighting controller): that level belongs to
    /// the Fn keys, so the automatic re-apply at startup and after a power-mode change must not
    /// write the saved <c>KbBrightLevel</c> over manual Fn-key changes. Controller models keep
    /// re-applying their saved preset. Explicit restore when sync stops is unchanged.
    /// </summary>
    public static void ReapplySavedPreset()
    {
        if (!CanReapplySavedPreset) return;
        RestoreSavedPreset();
    }

    internal static bool ShouldRestoreBrightnessOnStartup(
        bool enabled, bool hasLightingController, bool workerRunning, bool brightnessAvailable) =>
        enabled && !hasLightingController && !workerRunning && brightnessAvailable;

    /// <summary>
    /// Opt-in startup restore for brightness-only keyboards: writes the saved
    /// <c>KbBrightLevel</c> once at startup when <c>KbBrightStartup</c> is on. Controller models
    /// already restore their preset via <see cref="ReapplySavedPreset"/>; sync-owned sessions are
    /// left to the worker.
    /// </summary>
    public static void ApplySavedBacklightAtStartup()
    {
        var enabled = SettingsManager.Get("KbBrightStartup", 0) == 1;
        if (!enabled) return;
        var hasLightingController = KeyboardLighting.IsAvailable();
        if (hasLightingController) return;
        if (_running) return;

        AcerWmiManager.LoadKeyboardBrightnessLevels();
        var path = AcerWmiManager.GetKeyboardBacklightPath();
        var brightnessAvailable = path != AcerWmiManager.KeyboardBacklightPath.None
            && !(path == AcerWmiManager.KeyboardBacklightPath.Wmi
                 && AcerWmiManager.KeyboardBrightnessStepsReduced);

        if (!ShouldRestoreBrightnessOnStartup(enabled, hasLightingController, _running, brightnessAvailable))
            return;
        RestoreBrightness();
    }

    private static long _localPauseUntilTicks;

    /// <summary>
    /// Skips frames while the firmware plays an acknowledgement, so sync doesn't erase it. The
    /// deadline lives in settings because the dashboard and tray are separate processes.
    /// </summary>
    public static void Pause(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds).Ticks;
        Volatile.Write(ref _localPauseUntilTicks, until);
        SettingsManager.Save("KbSyncPauseUntil", until);
    }

    private static bool Paused() =>
        DateTime.UtcNow.Ticks < Math.Max(
            Volatile.Read(ref _localPauseUntilTicks),
            SettingsManager.Get("KbSyncPauseUntil", 0L));

    /// <summary>Whether the lid follows the sync, or the keyboard alone.</summary>
    private static bool WritesLogo() =>
        !string.Equals(SettingsManager.Get("KbSyncTarget", TargetBoth), TargetKeyboard,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The static colours of the preset in use. Area Static gives each zone its own colour; Global,
    /// an Area animation or anything else gives one colour for all four. Read live so a colour edit
    /// while sync is on takes effect without stopping it.
    /// </summary>
    private static KeyboardColor[] BaseColors()
    {
        var colors = new KeyboardColor[ZoneCount];
        var area = string.Equals(SettingsManager.Get("KbLightingSource", "Global"), "Area",
                       StringComparison.OrdinalIgnoreCase)
                   && string.Equals(SettingsManager.Get("KbStyle", "Static"), "Static",
                       StringComparison.OrdinalIgnoreCase);

        if (area)
        {
            for (var i = 0; i < ZoneCount; i++)
                colors[i] = KeyboardColor.FromHex(SettingsManager.Get($"KbZone{i + 1}", "#B388FF"));
            return colors;
        }

        var color = KeyboardColor.FromHex(SettingsManager.Get("KbGlobal_Color", "#B388FF"));
        for (var i = 0; i < ZoneCount; i++) colors[i] = color;
        return colors;
    }

    private static KeyboardColor AverageColor(IReadOnlyList<KeyboardColor> colors)
    {
        if (colors.Count == 0) return KeyboardColor.White;

        long red = 0, green = 0, blue = 0;
        foreach (var color in colors)
        {
            red += color.R;
            green += color.G;
            blue += color.B;
        }

        return new KeyboardColor(
            (byte)(red / colors.Count), (byte)(green / colors.Count), (byte)(blue / colors.Count));
    }

    /// <summary>The brightness cap of the preset in use: Area's slider or Global's.</summary>
    private static int BaseBrightness()
    {
        var area = string.Equals(SettingsManager.Get("KbLightingSource", "Global"), "Area",
            StringComparison.OrdinalIgnoreCase);
        return Math.Clamp(
            SettingsManager.Get(area ? "KbBrightness" : "KbGlobal_Brightness", 100), 0, 100);
    }

    private static bool AreaDynamic() =>
        string.Equals(SettingsManager.Get("KbLightingSource", "Global"), "Area",
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(SettingsManager.Get("KbStyle", "Static"), "Dynamic",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The effect sound sync should run: Global's effect, or Area Dynamic's.</summary>
    private static KeyboardEffect BaseEffect()
    {
        if (AreaDynamic())
            return AcerKeyboard.ParseEffect(SettingsManager.Get("KbEffect", "Breathing"));

        var area = string.Equals(SettingsManager.Get("KbLightingSource", "Global"), "Area",
            StringComparison.OrdinalIgnoreCase);
        return area
            ? KeyboardEffect.Static
            : AcerKeyboard.ParseEffect(SettingsManager.Get("KbGlobal_Effect", "Static"));
    }

    /// <summary>The effect's speed byte; Global stores five steps, Area stores 1-9.</summary>
    private static int BaseSpeed()
    {
        if (AreaDynamic())
            return Math.Clamp(SettingsManager.Get("KbSpeed", 4),
                AcerKeyboard.MinSpeed, AcerKeyboard.MaxSpeed);

        var step = Math.Clamp(SettingsManager.Get("KbGlobal_Speed", 3), 1, 5);
        return AcerKeyboard.MinSpeed + (step - 1) * 2;
    }

    private static void Loop()
    {
        try
        {
            if (_source == SourceSound) SoundLoop();
            else ScreenLoop();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Lighting sync: the {_source} worker stopped.", ex);
            _running = false;
            _failedAt = DateTime.UtcNow;
            RestoreSavedPreset();
        }
    }

    private static void ScreenLoop()
    {
        using var capture = new ScreenCapture(Columns, Rows);
        var zones = new KeyboardColor[ZoneCount];
        var logo = KeyboardColor.White;
        var frame = 0;
        var envelope = new SoundEnvelope();
        var samples = new float[SpectrumAnalyzer.Size];
        SpectrumSource? spectrum = null;
        var sourceWarned = false;
        long settingsReadAt = 0;
        var cachedPaused = false;
        var cachedWanted = false;
        var cachedRate = ScreenRateMs;
        var cachedSaturation = 1f;
        var cachedCap = 100;
        var cachedSensitivity = 4;
        var cachedFloor = 0;
        var cachedDebug = false;
        var cachedWritesLogo = true;

        try
        {
            while (_running)
            {
                var nowTicks = Environment.TickCount64;
                if (settingsReadAt == 0 || nowTicks - settingsReadAt >= 250)
                {
                    settingsReadAt = nowTicks;
                    cachedPaused = Paused();
                    cachedWanted = SettingsManager.Get("KbScreenPulse", 0) == 1;
                    cachedRate = Math.Clamp(SettingsManager.Get("KbSyncRate",
                        SettingsManager.Get("KbScreenSyncRate", ScreenRateMs)), 80, 500);
                    cachedSaturation = Math.Clamp(
                        SettingsManager.Get("KbSyncSaturation", 100), 0, 200) / 100f;
                    cachedCap = BaseBrightness();
                    cachedSensitivity = Math.Clamp(SettingsManager.Get("KbSoundSensitivity", 4), 1, 10);
                    cachedFloor = Math.Clamp(SettingsManager.Get("KbSyncFloor", 0), 0, 10);
                    cachedDebug = SettingsManager.Get("KbSyncDebug", 0) == 1;
                    cachedWritesLogo = WritesLogo();
                }

                if (cachedPaused || DateTime.UtcNow.Ticks < Volatile.Read(ref _localPauseUntilTicks))
                {
                    Thread.Sleep(50);
                    continue;
                }

                if (_diagnostic == "writes")
                {
                    // Diagnostic: reproduce the write cadence with no audio client in the process,
                    // so a latency report can be attributed to the ACPI calls alone.
                    WriteBrightness(Environment.TickCount64 / 250 % 2 == 0 ? 100 : 0);
                    Thread.Sleep(20);
                    continue;
                }

                var wanted = cachedWanted;
                if (wanted && spectrum == null && !sourceWarned)
                {
                    spectrum = SpectrumSource.TryCreate();
                    if (spectrum == null)
                    {
                        Logger.Warn("Screen sync: no audio output for the pulse.");
                        sourceWarned = true;
                    }
                    else
                    {
                        envelope.Configure(spectrum.SampleRate);
                        envelope.Reset();
                    }
                }
                else if (!wanted && spectrum != null)
                {
                    spectrum.Dispose();
                    spectrum = null;
                    sourceWarned = false;
                    envelope.Reset();
                }

                var pulseOn = wanted && spectrum != null;
                var rate = pulseOn ? PulseRateMs : cachedRate;
                var saturation = cachedSaturation;
                var cap = cachedCap;

                // At 50 Hz the pulse is smooth; the screen only needs a new frame every third one.
                if (frame % (pulseOn ? 3 : 1) == 0 && capture.TryCapture(out var pixels))
                {
                    if (!_running) break;

                    ReadZones(pixels, zones, saturation);
                    logo = Average(pixels, saturation);
                }

                var brightness = cap;
                if (pulseOn && spectrum != null)
                {
                    float bass = 0f, mid = 0f, full = 0f;
                    if (spectrum.Read(samples))
                        envelope.Analyze(samples, out bass, out mid, out full);

                    var sensitivity = cachedSensitivity;
                    var floor = cachedFloor;
                    var gain = 0.5f + sensitivity * 0.1f;
                    var level = envelope.Beat(bass, mid, full, gain, PulseRateMs / 1000f);
                    brightness = (int)Math.Round((floor + level * (100 - floor)) * cap / 100.0);

                    if (cachedDebug && frame % 25 == 0)
                        Logger.Info($"Screen sync (pulse): bass={bass:0.000} full={full:0.000} " +
                                    $"level={level:0.00} brightness={brightness}");
                }

                WriteFrame(zones, Math.Clamp(brightness, 0, 100), logo,
                    frame % LogoEveryFrames == 0 && cachedWritesLogo);

                frame++;
                Thread.Sleep(rate);
            }
        }
        finally
        {
            spectrum?.Dispose();
        }
    }

    private static void SoundLoop()
    {
        var zones = BaseColors();
        var levels = new int[ZoneCount];
        var baseline = 0f;
        var pulse = 0f;
        var frame = 0;
        var mode = "";
        var heard = SoundModePeak;
        var logoWritten = false;
        AudioMeter? meter = null;
        SpectrumSource? spectrum = null;
        var analyzer = new SpectrumAnalyzer();
        var endpointCheckedAt = DateTime.MinValue;
        var lastReopenTarget = "";
        var envelope = new SoundEnvelope();
        var samples = new float[SpectrumAnalyzer.Size];
        long settingsReadAt = 0;
        var cachedPaused = false;
        var cachedSoundMode = SoundModeSpectrum;
        var cachedCeiling = 100;
        var cachedSensitivity = 4;
        var cachedDebug = false;

        try
        {
            while (_running)
            {
                var nowTicks = Environment.TickCount64;
                if (settingsReadAt == 0 || nowTicks - settingsReadAt >= 250)
                {
                    settingsReadAt = nowTicks;
                    cachedPaused = Paused();
                    cachedSoundMode = _brightnessOnly
                        ? SettingsManager.Get("KbBrightSyncMode", SoundModeVibe)
                        : SettingsManager.Get("KbSoundMode", SoundModeSpectrum);
                    cachedCeiling = _brightnessOnly ? 100 : BaseBrightness();
                    cachedSensitivity = Math.Clamp(SettingsManager.Get("KbSoundSensitivity", 4), 1, 10);
                    cachedDebug = SettingsManager.Get("KbSyncDebug", 0) == 1;
                }

                if (cachedPaused || DateTime.UtcNow.Ticks < Volatile.Read(ref _localPauseUntilTicks))
                {
                    Thread.Sleep(50);
                    continue;
                }

                if (_diagnostic == "writes")
                {
                    // Diagnostic: reproduce the write cadence with no audio client in the process,
                    // so a latency report can be attributed to the ACPI calls alone.
                    WriteBrightness(Environment.TickCount64 / 250 % 2 == 0 ? 100 : 0);
                    Thread.Sleep(20);
                    continue;
                }

                var soundMode = cachedSoundMode;

                var desired = soundMode switch
                {
                    var m when string.Equals(m, SoundModePeak, StringComparison.OrdinalIgnoreCase) => SoundModePeak,
                    var m when string.Equals(m, SoundModeBeat, StringComparison.OrdinalIgnoreCase) => SoundModeBeat,
                    var m when string.Equals(m, SoundModeVibe, StringComparison.OrdinalIgnoreCase) => SoundModeVibe,
                    _ => SoundModeSpectrum
                };

                // A single-colour backlight has no zones to split, so Spectrum becomes Peak.
                if (_brightnessOnly && desired == SoundModeSpectrum) desired = SoundModePeak;

                if (!string.Equals(desired, mode, StringComparison.Ordinal))
                {
                    meter?.Dispose();
                    meter = null;
                    spectrum?.Dispose();
                    spectrum = null;
                    mode = desired;
                    baseline = 0f;
                    pulse = 0f;
                    Array.Clear(levels);
                    envelope.Reset();
                    logoWritten = false;

                    spectrum = SpectrumSource.TryCreate();
                    if (spectrum == null)
                    {
                        // A virtual or Bluetooth output can be the default and still refuse loopback
                        // capture, but it keeps reporting its peak. Follow that instead of going dark.
                        meter = AudioMeter.TryCreate();
                        if (meter != null && mode != SoundModePeak)
                            Logger.Info($"Sound sync: no loopback capture; {mode} follows the peak meter.");
                    }

                    if (meter == null && spectrum == null)
                    {
                        Logger.Warn($"Sound sync: no audio source for {mode}.");
                        _running = false;
                        _failedAt = DateTime.UtcNow;
                        RestoreSavedPreset();
                        return;
                    }

                    heard = spectrum != null ? mode : SoundModePeak;

                    if (spectrum != null)
                    {
                        envelope.Configure(spectrum.SampleRate);
                        _lastEndpoint = spectrum.EndpointId;
                        Logger.Info($"Sound sync: capturing {spectrum.EndpointId} " +
                                    $"(default {DefaultRenderEndpointId()}).");
                    }
                }

                // A capture stays bound to the endpoint it opened, so switching the default output
                // would leave it listening to a device that now returns silence. Reopen on the new
                // default instead. Once a second: an enumerator call, not something to do per frame.
                if (DateTime.UtcNow - endpointCheckedAt >= TimeSpan.FromSeconds(1))
                {
                    endpointCheckedAt = DateTime.UtcNow;

                    var current = DefaultRenderEndpointId();
                    var captured = spectrum?.EndpointId ?? meter?.EndpointId ?? "";

                    if (current.Length > 0 && captured.Length > 0 &&
                        !string.Equals(current, captured, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(current, lastReopenTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Info($"Sound sync: the default output changed to {current}; reopening.");
                        lastReopenTarget = current;

                        spectrum?.Dispose();
                        spectrum = null;
                        meter?.Dispose();
                        meter = null;

                        mode = "";
                        Array.Clear(levels);
                        envelope.Reset();
                        logoWritten = false;
                        continue;
                    }
                }

                if (frame % 25 == 0)
                    zones = BaseColors();

                // The saved level is what the backlight returns to when sync stops; the pulse itself
                // uses the full five steps, because a 25% ceiling would be barely visible.
                var ceiling = cachedCeiling;
                var sensitivity = cachedSensitivity;
                var gain = 0.5f + sensitivity * 0.1f;
                var rate = _brightnessOnly ? BrightnessSoundRateMs : SoundRateMs;
                var dt = rate / 1000f;

                if (cachedDebug && frame % 25 == 0)
                {
                    Logger.Info($"Sound sync ({mode}) base=" +
                                $"{string.Join(",", zones.Select(z => z.ToHex()))} cap={ceiling}");
                }

                var haveSamples = spectrum?.Read(samples) == true;

                // A capture can be invalidated without the default moving - a headset that drops and
                // is immediately replaced by the same virtual device is the reported case. The client
                // then returns an error instead of silence; rebuild it rather than pulse nothing.
                if (spectrum is { ReadFailed: true })
                {
                    Logger.Info("Sound sync: the capture was invalidated; reopening.");

                    spectrum.Dispose();
                    spectrum = null;
                    meter?.Dispose();
                    meter = null;

                    mode = "";
                    lastReopenTarget = "";
                    Array.Clear(levels);
                    envelope.Reset();
                    logoWritten = false;
                    continue;
                }

                if (heard == SoundModePeak)
                {
                    int brightness;

                    if (spectrum != null)
                    {
                        float bass = 0f, mid = 0f, full = 0f;
                        if (haveSamples) envelope.Analyze(samples, out bass, out mid, out full);
                        var level = envelope.Overall(bass, full, gain, dt);
                        brightness = (int)Math.Round(level * ceiling);

                        if (cachedDebug && frame % 25 == 0)
                            Logger.Info($"Sound sync (Overall): bass={bass:0.000} full={full:0.000} " +
                                        $"level={level:0.00} brightness={brightness}");
                    }
                    else if (meter != null)
                    {
                        // Fallback for endpoints whose mix format the spectrum reader cannot open.
                        var peak = meter.Peak();
                        var transient = Math.Max(0f, peak - baseline);
                        baseline += (peak - baseline) * (1f - MathF.Exp(-dt / 0.5f));
                        pulse = Math.Max(transient, pulse * MathF.Exp(-dt / 0.15f));
                        var presence = Math.Max(0f, peak - 0.08f) * 0.35f;
                        var level = Math.Clamp(pulse * gain + presence, 0f, 1f);
                        brightness = (int)Math.Round(level * ceiling);

                        if (cachedDebug && frame % 25 == 0)
                            Logger.Info($"Sound sync (Peak fallback): peak={peak:0.00} " +
                                        $"pulse={pulse:0.00} brightness={brightness}");
                    }
                    else
                    {
                        brightness = 0;
                    }

                    for (var i = 0; i < levels.Length; i++) levels[i] = brightness;
                }
                else if (heard == SoundModeBeat && spectrum != null)
                {
                    float bass = 0f, mid = 0f, full = 0f;
                    if (haveSamples) envelope.Analyze(samples, out bass, out mid, out full);
                    var level = envelope.Beat(bass, mid, full, gain, dt);
                    var brightness = (int)Math.Round(level * ceiling);
                    for (var i = 0; i < levels.Length; i++) levels[i] = brightness;

                    if (cachedDebug && frame % 25 == 0)
                        Logger.Info($"Sound sync (Beat): bass={bass:0.000} mid={mid:0.000} " +
                                    $"level={level:0.00} brightness={brightness}");
                }
                else if (heard == SoundModeVibe && spectrum != null)
                {
                    float bass = 0f, mid = 0f, full = 0f, high = 0f, voiceLow = 0f, voiceHigh = 0f;
                    if (haveSamples)
                        envelope.Analyze(samples, out bass, out mid, out full,
                            out high, out voiceLow, out voiceHigh);

                    var step = envelope.Vibe(bass, mid, full, high, voiceLow, voiceHigh, gain, dt);
                    var brightness = (int)Math.Round(step / 4.0 * ceiling);
                    for (var i = 0; i < levels.Length; i++) levels[i] = brightness;

                    if (cachedDebug && frame % 25 == 0)
                        Logger.Info($"Sound sync (Vibe): step={step} bass={bass:0.000} " +
                                    $"high={high:0.000} full={full:0.000} brightness={brightness}");
                }
                else if (spectrum != null)
                {
                    if (haveSamples)
                    {
                        analyzer.Analyze(samples, spectrum.SampleRate, sensitivity, ceiling, levels);
                        _lastRms = Rms(samples);
                        _lastPeak = levels.Max();
                        Array.Copy(levels, LastBands, Math.Min(levels.Length, LastBands.Length));
                    }

                    if (cachedDebug && frame % 25 == 0)
                        Logger.Info($"Sound sync (Spectrum): {string.Join(",", levels)}");
                }

                WriteSnapshot();

                // A bundle should say whether sound sync heard anything: silence is the commonest reason it
                // looks broken, and the levels are otherwise only visible with the debug flag set.
                var loudest = levels.Max();
                if (loudest > 0)
                {
                    _silentFrames = 0;
                    if (!_audioNoted)
                    {
                        _audioNoted = true;
                        Logger.Info($"Sound sync: audio detected (peak band {loudest}%).");
                    }
                }
                else if (!_silenceNoted && ++_silentFrames > 50)
                {
                    _silenceNoted = true;
                    Logger.Info("Sound sync: no audio for 2 s, so the lighting is being held at zero. " +
                                "Check the default output device, or that something is playing.");
                }

                if (_brightnessOnly)
                {
                    if (_diagnostic == "capture")
                    {
                        // Diagnostic: the audio client runs, the backlight is untouched.
                        if (SettingsManager.Get("KbSyncDebug", 0) == 1 && frame % 25 == 0)
                            Logger.Info($"Sound sync (diagnostic capture): level={levels.Max()} (not written)");
                    }
                    else
                    {
                        WriteBrightness(levels.Max());
                    }
                }
                else
                {
                    // The lid is a separate, slower device: setting it once avoids the stutter
                    // heard when its brightness or speed is rewritten per frame.
                    if (!logoWritten && WritesLogo() && _logoAvailable)
                    {
                        _logoAvailable = AcerKeyboard.SetEffect(
                            KeyboardEffect.Static, BaseBrightness(), 0, leftwards: false,
                            AverageColor(zones), AcerKeyboard.LidDevice);
                        logoWritten = true;
                    }

                    var effect = BaseEffect();
                    if (effect == KeyboardEffect.Static)
                    {
                        WriteZones(zones, levels, AverageColor(zones), levels.Max(), false);
                    }
                    else
                    {
                        WriteEffect(effect, levels.Max(), BaseSpeed(), AverageColor(zones));
                    }
                }

                frame++;
                Thread.Sleep(rate);
            }
        }
        finally
        {
            meter?.Dispose();
            spectrum?.Dispose();
        }
    }

    private static void WriteEffect(
        KeyboardEffect effect, int brightness, int speed, KeyboardColor color)
    {
        _lastFrameWritten = KeyboardLighting.SetEffect(effect, brightness, speed, leftwards: false, color);
        if (!_lastFrameWritten &&
            !_writeWarned)
        {
            Logger.Warn("Lighting sync: the keyboard refused an effect frame.");
            _writeWarned = true;
        }
    }

    private static void WriteZones(
        IReadOnlyList<KeyboardColor> zones, IReadOnlyList<int> levels,
        KeyboardColor logo, int logoBrightness, bool writeLogo)
    {
        _lastFrameWritten = KeyboardLighting.SetZoneColors(zones, levels);
        if (!_lastFrameWritten && !_writeWarned)
        {
            Logger.Warn("Lighting sync: the keyboard refused a frame.");
            _writeWarned = true;
        }

        if (writeLogo && _logoAvailable)
        {
            _logoAvailable = AcerKeyboard.SetEffect(
                KeyboardEffect.Static, logoBrightness, 0, leftwards: false, logo, AcerKeyboard.LidDevice);
        }
    }

    private static void WriteFrame(KeyboardColor[] zones, int brightness, KeyboardColor logo, bool writeLogo)
    {
        var levels = new int[ZoneCount];
        for (var i = 0; i < levels.Length; i++) levels[i] = brightness;
        WriteZones(zones, levels, logo, brightness, writeLogo);
    }


    /// <summary>Four equal screen columns, left to right, as zone colours.</summary>
    private static void ReadZones(byte[] bgra, KeyboardColor[] zones, float saturation)
    {
        var zoneWidth = Columns / ZoneCount;

        for (var zone = 0; zone < ZoneCount; zone++)
        {
            long red = 0, green = 0, blue = 0;
            var count = 0;

            for (var y = 0; y < Rows; y++)
            {
                var row = y * Columns * 4;
                for (var x = zone * zoneWidth; x < (zone + 1) * zoneWidth; x++)
                {
                    var i = row + x * 4;
                    blue += bgra[i];
                    green += bgra[i + 1];
                    red += bgra[i + 2];
                    count++;
                }
            }

            zones[zone] = Saturate(new KeyboardColor(
                (byte)(red / count), (byte)(green / count), (byte)(blue / count)), saturation);
        }
    }

    private static KeyboardColor Average(byte[] bgra, float saturation)
    {
        long red = 0, green = 0, blue = 0;
        var count = bgra.Length / 4;

        for (var i = 0; i < bgra.Length; i += 4)
        {
            blue += bgra[i];
            green += bgra[i + 1];
            red += bgra[i + 2];
        }

        return Saturate(new KeyboardColor(
            (byte)(red / count), (byte)(green / count), (byte)(blue / count)), saturation);
    }

    /// <summary>
    /// Software saturation around luminance: 0 is grey, 1 unchanged, 2 twice as saturated. The LEDs
    /// have no saturation control; this changes the RGB values sent to them.
    /// </summary>
    private static KeyboardColor Saturate(KeyboardColor color, float factor)
    {
        if (Math.Abs(factor - 1f) < 0.001f) return color;

        var luma = 0.299f * color.R + 0.587f * color.G + 0.114f * color.B;
        byte Mix(byte channel) => (byte)Math.Clamp(luma + (channel - luma) * factor, 0, 255);

        return new KeyboardColor(Mix(color.R), Mix(color.G), Mix(color.B));
    }

    /// <summary>Puts the keyboard back on the preset that was in use before sync started.</summary>
    private static void RestoreSavedPreset()
    {
        try
        {
            if (!KeyboardLighting.IsAvailable())
            {
                // A five-step backlight has no controller to restore: the EC level is the lighting.
                // This runs without the sync worker (a mode change or startup), so the worker's own
                // _brightnessOnly flag is not set yet and cannot be used as the gate here.
                RestoreBrightness();
                return;
            }

            var source = SettingsManager.Get("KbLightingSource", "Global");
            if (string.Equals(source, "Area", StringComparison.OrdinalIgnoreCase))
                RestoreArea();
            else
                RestoreGlobal();
        }
        catch (Exception ex)
        {
            Logger.Warn("Lighting sync: could not restore the saved lighting.", ex);
        }
    }

    /// <summary>
    /// Snap a 0-100 level to the firmware's five steps. The path is allowed to reach 0 between
    /// hits: pr4u reported that stopping at 25% made the beat read as a level change rather than
    /// a pulse. The saved level is restored when sync stops.
    /// </summary>
    private static int SnapBrightness(int raw) =>
        AcerWmiManager.NearestKeyboardBrightness(Math.Clamp(raw, 0, 100));

    /// <summary>
    /// How often the beat may set a level. The EC HID path is a cheap feature report; the WMI path is
    /// an ACPI method call, and on at least one model (ANV15-51) sustained ACPI traffic starves the
    /// audio driver - a read-only EC probe reproduces the same crackle without writing anything, so
    /// the calls themselves are the problem, not what they carry.
    /// </summary>
    private static int BrightnessFloorMs()
    {
        if (_brightnessFloorMs > 0) return _brightnessFloorMs;

        var path = AcerWmiManager.GetKeyboardBacklightPath();
        // Only the ACPI path has evidence against it. A HID five-step keyboard keeps the original
        // 70 ms, so nothing about its effect changes.
        _brightnessFloorMs = path == AcerWmiManager.KeyboardBacklightPath.Wmi ? 500 : 70;
        Logger.Info($"Lighting sync: beat writes every {_brightnessFloorMs} ms ({path} backlight).");
        return _brightnessFloorMs;
    }

    private static void WriteBrightness(int raw)
    {
        if (_brightnessUnavailable) return;

        var level = SnapBrightness(raw);
        if (level == _lastBrightness) return;

        var now = DateTime.UtcNow;
        if ((now - _lastBrightnessWrite).TotalMilliseconds < BrightnessFloorMs()) return;

        // Verify every eighth write instead of all of them: the read-back is a third ACPI call, and
        // a refused level is still noticed within about a second.
        var verify = ++_brightnessWrites % 8 == 0;

        if (!AcerWmiManager.SetKeyboardBrightness(level, verify))
        {
            if (++_brightnessFailures >= 3)
            {
                // A model that refuses this write should stop being asked: every retry is three
                // ACPI calls a second that cannot succeed.
                _brightnessUnavailable = true;
                Logger.Warn("Sound sync: the backlight refused the level repeatedly; the beat effect is off until the next start.");
            }
            else if (!_brightnessWarned)
            {
                Logger.Warn("Sound sync: the backlight refused a level; keeping the last one.");
                _brightnessWarned = true;
            }

            return;
        }

        _brightnessFailures = 0;
        _lastBrightness = level;
        _lastBrightnessWrite = now;

        if (SettingsManager.Get("KbSyncDebug", 0) == 1)
            Logger.Info($"Sound sync (brightness): level={level}");
    }

    private static void RestoreBrightness()
    {
        var level = Math.Clamp(SettingsManager.Get("KbBrightLevel", 100), 0, 100);
        if (AcerWmiManager.SetKeyboardBrightness(level))
            Logger.Info($"Lighting sync: restored the backlight to {level}%.");
        else
            Logger.Warn("Lighting sync: could not restore the backlight level.");
    }

    private static void RestoreGlobal()
    {
        var effect = AcerKeyboard.ParseEffect(SettingsManager.Get("KbGlobal_Effect", "Static"));
        var brightness = Math.Clamp(SettingsManager.Get("KbGlobal_Brightness", 100), 0, 100);
        var color = KeyboardColor.FromHex(SettingsManager.Get("KbGlobal_Color", "#B388FF"));
        var step = Math.Clamp(SettingsManager.Get("KbGlobal_Speed", 3), 1, 5);
        var speed = AcerKeyboard.MinSpeed + (step - 1) * 2;

        if (effect == KeyboardEffect.Static)
            KeyboardLighting.SetZoneColors(Enumerable.Repeat(color, ZoneCount).ToArray(), brightness);
        else
            KeyboardLighting.SetEffect(effect, brightness, speed, leftwards: false, color);

        if (effect is KeyboardEffect.Static or KeyboardEffect.Breathing or KeyboardEffect.Neon)
            AcerKeyboard.SetEffect(effect, brightness, step, leftwards: false, color, AcerKeyboard.LidDevice);
    }

    private static void RestoreArea()
    {
        var style = SettingsManager.Get("KbStyle", "Static");
        var brightness = Math.Clamp(SettingsManager.Get("KbBrightness", 100), 0, 100);

        if (string.Equals(style, "Dynamic", StringComparison.OrdinalIgnoreCase))
        {
            var effect = AcerKeyboard.ParseEffect(SettingsManager.Get("KbEffect", "Breathing"));
            var speed = Math.Clamp(SettingsManager.Get("KbSpeed", 4), AcerKeyboard.MinSpeed, AcerKeyboard.MaxSpeed);
            var color = KeyboardColor.FromHex(
                SettingsManager.Get("KbZone1", SettingsManager.Get("KbGlobal_Color", "#B388FF")));
            KeyboardLighting.SetEffect(effect, brightness, speed, leftwards: false, color);
        }
        else
        {
            var colors = Enumerable.Range(1, ZoneCount)
                .Select(i => KeyboardColor.FromHex(SettingsManager.Get($"KbZone{i}", "#B388FF")))
                .ToArray();
            KeyboardLighting.SetZoneColors(colors, brightness);
        }

        var logoEffect = AcerKeyboard.ParseEffect(SettingsManager.Get("KbLogo_Effect", "Static"));
        if (logoEffect is KeyboardEffect.Static or KeyboardEffect.Breathing or KeyboardEffect.Neon)
        {
            AcerKeyboard.SetEffect(
                logoEffect,
                Math.Clamp(SettingsManager.Get("KbLogo_Brightness", 100), 0, 100),
                Math.Clamp(SettingsManager.Get("KbLogo_Speed", 3), 1, 5),
                leftwards: false,
                KeyboardColor.FromHex(SettingsManager.Get("KbLogo_Color", "#B388FF")),
                AcerKeyboard.LidDevice);
        }
    }

    /// <summary>What the sound sync last saw, for the diagnostics bundle.</summary>
    internal static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        // The sync runs in the tray and the export button is in the dashboard, so the tray leaves
        // the last frame in a small file and the export reads that when its own state is empty.
        if (_lastEndpoint.Length == 0)
        {
            try
            {
                if (File.Exists(SnapshotPath) &&
                    JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(SnapshotPath))
                        is { } saved)
                {
                    return saved;
                }
            }
            catch
            {
                // A missing or half-written file just means no live state to report.
            }
        }

        return BuildSnapshot();
    }

    private static Dictionary<string, object?> BuildSnapshot()
    {
        // One enumerator call, used for both fields, so the two cannot disagree.
        var defaultEndpoint = DefaultRenderEndpointId();

        return new Dictionary<string, object?>
        {
            ["running"] = _running,
            ["source"] = _source,
            ["soundMode"] = SettingsManager.Get("KbSoundMode", SoundModeSpectrum),
            ["lightingSource"] = SettingsManager.Get("KbLightingSource", "Global"),
            ["style"] = SettingsManager.Get("KbStyle", "Static"),
            ["endpointCaptured"] = _lastEndpoint,
            ["defaultEndpoint"] = defaultEndpoint,
            ["captureMatchesDefault"] = _lastEndpoint.Length > 0 &&
                string.Equals(_lastEndpoint, defaultEndpoint, StringComparison.OrdinalIgnoreCase),
            ["bands"] = LastBands.ToArray(),
            ["peakBand"] = _lastPeak,
            ["rms"] = Math.Round(_lastRms, 5),
            ["lastFrameWritten"] = _lastFrameWritten,
            ["keyboard"] = AcerKeyboard.IsAvailable() ? "Enek" : KeyboardLighting.IsAvailable() ? "Wmi" : "none",
            ["effectsWritable"] = KeyboardLighting.EffectsWritable,
            ["writtenAt"] = DateTime.Now.ToString("O")
        };
    }

    private static string SnapshotPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Nitrous", "lighting-sync.json");

    private static readonly object SnapshotGate = new();
    private static DateTime _snapshotWrittenAt = DateTime.MinValue;

    /// <summary>Leaves the last frame for the diagnostics export, at most once a second.</summary>
    private static void WriteSnapshot(bool force = false)
    {
        lock (SnapshotGate)
        {
            if (!force && (DateTime.UtcNow - _snapshotWrittenAt).TotalSeconds < 1) return;
            _snapshotWrittenAt = DateTime.UtcNow;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
            File.WriteAllText(SnapshotPath, JsonSerializer.Serialize(BuildSnapshot()));
        }
        catch
        {
            // Diagnostics must never disturb the lighting.
        }
    }

    private static float Rms(float[] samples)
    {
        var sum = 0f;
        foreach (var sample in samples) sum += sample * sample;
        return samples.Length == 0 ? 0f : MathF.Sqrt(sum / samples.Length);
    }

    /// <summary>
    /// Active render endpoints, the default first. A machine can make a virtual output the default
    /// (FxSound, a Bluetooth stack) and that device may refuse loopback capture, so the capture and
    /// the meter walk the list instead of giving up on the first refusal. The caller owns the
    /// returned device interfaces.
    /// </summary>
    private static List<(IMMDevice Device, string Id)> RenderEndpoints()
    {
        var found = new List<(IMMDevice Device, string Id)>();
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out var preferred) == 0 && preferred != null)
            {
                preferred.GetId(out var id);
                found.Add((preferred, id ?? "default output"));
            }

            if (enumerator.EnumAudioEndpoints(0, 1, out var devices) == 0 && devices != null)
            {
                try
                {
                    devices.GetCount(out var count);
                    for (var index = 0; index < count; index++)
                    {
                        if (devices.Item(index, out var device) != 0 || device == null) continue;
                        device.GetId(out var id);
                        var key = id ?? $"output #{index}";
                        if (found.Any(entry => string.Equals(entry.Id, key, StringComparison.OrdinalIgnoreCase)))
                        {
                            ReleaseCom(device);
                            continue;
                        }
                        found.Add((device, key));
                    }
                }
                finally
                {
                    ReleaseCom(devices);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Sound sync: could not list the output devices.", ex);
        }
        finally
        {
            ReleaseCom(enumerator);
        }

        return found;
    }

    /// <summary>The current default output endpoint, or empty when Windows will not say.</summary>
    /// <remarks>
    /// Polled by the sound loop: a capture opened on the previous default keeps returning silence
    /// after the user switches outputs, which reads as a broken sync rather than the wrong device.
    /// </remarks>
    private static string DefaultRenderEndpointId()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null) return "";
            device.GetId(out var id);
            return id ?? "";
        }
        catch
        {
            return "";
        }
        finally
        {
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    /// <summary>Posts a device failure once per session; the tray retries a failed sync every 10 s.</summary>
    private static void WarnOnce(string key, string message, Exception? exception = null)
    {
        lock (LoggedSourceFailures)
        {
            if (!LoggedSourceFailures.Add(key)) return;
        }

        Logger.Warn(message, exception);
    }

    private static void ReleaseCom(object? instance)
    {
        if (instance != null && Marshal.IsComObject(instance))
        {
            try { Marshal.ReleaseComObject(instance); } catch { }
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(
            int dataFlow, int stateMask,
            [MarshalAs(UnmanagedType.Interface)] out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(
            int dataFlow, int role, [MarshalAs(UnmanagedType.Interface)] out IMMDevice endpoint);
        [PreserveSig] int GetDevice(
            [MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(
            ref Guid iid, int clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out int channelCount);
        [PreserveSig] int GetChannelsPeakValues(int channelCount, [Out] float[] peakValues);
        [PreserveSig] int QueryHardwareSupport(out int hardwareSupportMask);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(
            int shareMode, uint streamFlags, long bufferDuration, long periodicity,
            IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint bufferFrames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(
            ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAudioCaptureClient service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(
            out IntPtr data, out uint frameCount, out uint flags,
            out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frameCount);
        [PreserveSig] int GetNextPacketSize(out uint frameCount);
    }

    /// <summary>
    /// The default render endpoint's peak meter (system audio, not the microphone). The peak is
    /// square-rooted so quiet passages still move, and clamped after a modest gain.
    /// </summary>
    private sealed class AudioMeter : IDisposable
    {
        private IMMDevice? _device;
        private IAudioMeterInformation? _meter;

        /// <summary>The endpoint this meter is holding, so a default-device change can be noticed.</summary>
        public string EndpointId { get; private set; } = "";

        public static AudioMeter? TryCreate()
        {
            var endpoints = RenderEndpoints();
            for (var index = 0; index < endpoints.Count; index++)
            {
                var (device, id) = endpoints[index];
                var meter = new AudioMeter { _device = device, EndpointId = id };
                var iid = typeof(IAudioMeterInformation).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var instance) == 0 &&
                    instance is IAudioMeterInformation audio)
                {
                    meter._meter = audio;
                    for (var rest = index + 1; rest < endpoints.Count; rest++)
                        ReleaseCom(endpoints[rest].Device);
                    return meter;
                }

                WarnOnce("meter:" + id, $"Sound sync: {id} has no peak meter.");
                meter.Dispose();
            }

            return null;
        }

        public float Peak()
        {
            if (_meter == null || _meter.GetPeakValue(out var peak) != 0) return 0;
            return Math.Clamp(peak, 0f, 1f);
        }

        public void Dispose()
        {
            Release(_meter);
            Release(_device);
            _meter = null;
            _device = null;
        }

        private static void Release(object? instance)
        {
            if (instance != null && Marshal.IsComObject(instance))
            {
                try { Marshal.ReleaseComObject(instance); } catch { }
            }
        }

    }

    /// <summary>
    /// StretchBlt straight from the screen into a tiny 32-bit DIB. Scaling during the copy keeps a
    /// 1920x1080 desktop from being copied and then shrunk every frame.
    /// </summary>
    /// <summary>
    /// 2048-point FFT on the loopback samples, grouped into bass, low-mid, high-mid and treble.
    /// Each band is dB-mapped, smoothed with a fast release, and written to its own zone.
    /// </summary>
    internal sealed class SpectrumAnalyzer
    {
        public const int Size = 2048;

        /// <summary>The raw bass band level (0-1), before smoothing or sensitivity, for beat onsets.</summary>
        public float Bass { get; private set; }

        private readonly double[] _real = new double[Size];
        private readonly double[] _imaginary = new double[Size];
        private readonly double[] _window = new double[Size];
        private readonly float[] _bands = new float[ZoneCount];

        private static readonly (double Low, double High, double Gain)[] Bands =
        {
            (20, 200, 0.9),
            (200, 800, 1.0),
            (800, 3000, 1.1),
            (3000, 10000, 1.3)
        };

        public SpectrumAnalyzer()
        {
            for (var i = 0; i < Size; i++)
                _window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1));
        }

        /// <param name="samples">The latest mono loopback samples, at least <see cref="Size"/> of them.</param>
        public void Analyze(float[] samples, int sampleRate, int sensitivity, int ceiling, int[] levels)
        {
            if (sampleRate <= 0 || levels.Length < Bands.Length || samples.Length < Size) return;

            for (var i = 0; i < Size; i++)
            {
                _real[i] = samples[i] * _window[i];
                _imaginary[i] = 0;
            }

            Fft(_real, _imaginary);

            var scale = Size / 4.0; // a full-scale sine through the Hann window
            for (var band = 0; band < Bands.Length; band++)
            {
                var low = Math.Max(1, (int)(Bands[band].Low * Size / sampleRate));
                var high = Math.Min(Size / 2 - 1, (int)(Bands[band].High * Size / sampleRate));
                if (high < low) high = low;

                double sum = 0;
                var count = 0;
                for (var bin = low; bin <= high; bin++)
                {
                    var magnitudeSq = (_real[bin] * _real[bin]) + (_imaginary[bin] * _imaginary[bin]);
                    sum += magnitudeSq;
                    count++;
                }

                var rms = Math.Sqrt(sum / Math.Max(1, count)) / scale;
                var db = 20 * Math.Log10(Math.Max(rms, 1e-7));
                var raw = Math.Clamp((db + 55) / 55, 0, 1) * Bands[band].Gain;
                if (band == 0) Bass = (float)Math.Clamp(raw, 0, 1);

                var level = raw * (sensitivity / 4.0);
                _bands[band] = (float)Math.Max(Math.Min(level, 1), _bands[band] * 0.72);
                levels[band] = (int)Math.Round(_bands[band] * ceiling);
            }
        }

        private static void Fft(double[] real, double[] imaginary)
        {
            var n = real.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                var bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;

                if (i >= j) continue;
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }

            for (var length = 2; length <= n; length <<= 1)
            {
                var angle = -2 * Math.PI / length;
                var stepReal = Math.Cos(angle);
                var stepImaginary = Math.Sin(angle);

                for (var start = 0; start < n; start += length)
                {
                    double weightReal = 1, weightImaginary = 0;
                    for (var offset = 0; offset < length / 2; offset++)
                    {
                        var even = start + offset;
                        var odd = even + length / 2;
                        var oddReal = real[odd] * weightReal - imaginary[odd] * weightImaginary;
                        var oddImaginary = real[odd] * weightImaginary + imaginary[odd] * weightReal;

                        real[odd] = real[even] - oddReal;
                        imaginary[odd] = imaginary[even] - oddImaginary;
                        real[even] += oddReal;
                        imaginary[even] += oddImaginary;

                        var nextReal = weightReal * stepReal - weightImaginary * stepImaginary;
                        weightImaginary = weightReal * stepImaginary + weightImaginary * stepReal;
                        weightReal = nextReal;
                    }
                }
            }
        }
    }

    /// <summary>
    /// WASAPI loopback on the default render endpoint, downmixed to mono and kept in a short ring
    /// so the FFT always has the latest 2048 samples.
    /// </summary>
    /// <summary>
    /// Time-domain envelope ported from pr4u's KB-Breathe-Acer-Nitro. The kick band is a two-pole
    /// 150 Hz low-pass, the snare body a 2 kHz low-pass, and the levels are RMS over the latest
    /// audio window. Beat is an adaptive attack detector with an 80 ms hold and a straight fall;
    /// Overall follows the tune's loudness with an auto-ranged envelope.
    /// </summary>
    private sealed class SoundEnvelope
    {
        // Vibe tuning, in seconds: the hold is what makes a hit read as a pulse rather than a fade,
        // and the dwell stops the level chattering on busy material.
        private const float SoftHit = 0.55f;
        private const float BeatHoldSeconds = 0.11f;
        private const float HighHoldSeconds = 0.12f;
        private const float HighRefractorySeconds = 0.06f;
        private const float MinDwellSeconds = 0.06f;

        private float _bassCoefficient;
        private float _midCoefficient;
        private float _highCoefficient;
        private float _voiceLowCoefficient;
        private float _voiceMidCoefficient;
        private float _voiceHighCoefficient;

        // Persistent filter state for the Vibe bands. Bass/mid deliberately stay block-local: that
        // path is what testers tuned, and restarting its two poles per window costs a few ms.
        private float _high1;
        private float _high2;
        private float _voiceA1;
        private float _voiceA2;
        private float _voiceB1;
        private float _voiceB2;
        private float _voiceC1;
        private float _voiceC2;
        private float _voiceD1;

        // Vibe state, all in seconds because the sound loop is not a fixed 10 ms hop.
        private int _vibeLevel;
        private int _vibeBeatLevel;
        private float _vibeBeatHold;
        private float _vibeHighHold;
        private float _vibeHighLast = -1f;
        private float _vibeHighSlow;
        private float _vibeHighAvg;
        private int _vibeHighLevel;
        private float _vibeVoiceEnv;
        private float _vibeFullEnv;
        private float _vibeVoicePeak = 0.004f;
        private float _vibeAbove;
        private float _vibeBelow;
        private bool _vibeVoiceOn;
        private bool _vibeHighPitch;
        private float _vibePitch = 0.4f;
        private float _vibePitchCentre = 0.4f;
        private float _vibeAge = 1f;

        private float _bassSlow;
        private float _midSlow;
        private float _onsetAvg;
        private float _onsetPeak;
        private float _flash;
        private float _holdUntil;
        private float _time;
        private float _lastBeat;

        private float _hi = 0.004f;
        private float _lo;
        private float _env;

        public void Configure(int sampleRate)
        {
            var rate = Math.Max(8000, sampleRate);
            _bassCoefficient = 1f - MathF.Exp(-2f * MathF.PI * 150f / rate);
            _midCoefficient = 1f - MathF.Exp(-2f * MathF.PI * 2000f / rate);

            // Vibe bands, the same split pr4u uses: highs from 5 kHz, voice low half 300-1000 Hz and
            // high half 1-3.4 kHz. The ceilings are clamped so low sample rates stay stable.
            _highCoefficient = 1f - MathF.Exp(-2f * MathF.PI * Math.Min(5000f, rate * 0.3f) / rate);
            _voiceLowCoefficient = 1f - MathF.Exp(-2f * MathF.PI * 300f / rate);
            _voiceMidCoefficient = 1f - MathF.Exp(-2f * MathF.PI * 1000f / rate);
            _voiceHighCoefficient =
                1f - MathF.Exp(-2f * MathF.PI * Math.Min(3400f, rate * 0.3f) / rate);
        }

        public void Reset()
        {
            _bassSlow = _midSlow = _onsetAvg = _onsetPeak = 0f;
            _flash = _holdUntil = _time = 0f;
            _lastBeat = -1f;
            _hi = 0.004f;
            _lo = 0f;
            _env = 0f;

            _high1 = _high2 = 0f;
            _voiceA1 = _voiceA2 = _voiceB1 = _voiceB2 = 0f;
            _voiceC1 = _voiceC2 = _voiceD1 = 0f;

            _vibeLevel = _vibeBeatLevel = 0;
            _vibeBeatHold = _vibeHighHold = 0f;
            _vibeHighLast = -1f;
            _vibeHighSlow = _vibeHighAvg = 0f;
            _vibeHighLevel = 0;
            _vibeVoiceEnv = _vibeFullEnv = 0f;
            _vibeVoicePeak = 0.004f;
            _vibeAbove = _vibeBelow = 0f;
            _vibeVoiceOn = _vibeHighPitch = false;
            _vibePitch = _vibePitchCentre = 0.4f;
            _vibeAge = 1f;
        }

        public void Analyze(float[] samples, out float bass, out float mid, out float full)
        {
            Analyze(samples, out bass, out mid, out full,
                out _, out _, out _);
        }

        /// <summary>
        /// The same analysis plus the three Vibe bands. Vibe needs them every frame, so one pass
        /// computes all six and the three-band callers simply ignore the extras.
        /// </summary>
        public void Analyze(float[] samples, out float bass, out float mid, out float full,
            out float high, out float voiceLow, out float voiceHigh)
        {
            var low1 = 0f;
            var low2 = 0f;
            var body = 0f;
            double bassSum = 0;
            double midSum = 0;
            double fullSum = 0;
            double highSum = 0;
            double lowVoiceSum = 0;
            double highVoiceSum = 0;
            var count = 0;

            for (var i = 0; i < samples.Length; i++)
            {
                var sample = samples[i];
                low1 += _bassCoefficient * (sample - low1);
                low2 += _bassCoefficient * (low1 - low2);
                body += _midCoefficient * ((sample - low2) - body);

                // Highs: two cascaded 5 kHz high-passes, so vocals and mids do not leak in.
                _high1 += _highCoefficient * (sample - _high1);
                var pass1 = sample - _high1;
                _high2 += _highCoefficient * (pass1 - _high2);
                var highs = pass1 - _high2;

                // Voice, low half: 300 Hz high-pass then a 1 kHz two-pole low-pass.
                _voiceA1 += _voiceLowCoefficient * (sample - _voiceA1);
                var a1 = sample - _voiceA1;
                _voiceA2 += _voiceLowCoefficient * (a1 - _voiceA2);
                var a2 = a1 - _voiceA2;
                _voiceB1 += _voiceMidCoefficient * (a2 - _voiceB1);
                _voiceB2 += _voiceMidCoefficient * (_voiceB1 - _voiceB2);
                var lowVoice = _voiceB2;

                // Voice, high half: 1 kHz high-pass then a 3.4 kHz low-pass.
                _voiceC1 += _voiceMidCoefficient * (sample - _voiceC1);
                var c1 = sample - _voiceC1;
                _voiceC2 += _voiceMidCoefficient * (c1 - _voiceC2);
                var c2 = c1 - _voiceC2;
                _voiceD1 += _voiceHighCoefficient * (c2 - _voiceD1);
                var highVoice = _voiceD1;

                // Let both filter pairs settle before accumulating; the window starts cold.
                if (i < 128) continue;

                bassSum += low2 * low2;
                midSum += body * body;
                fullSum += sample * sample;
                highSum += highs * highs;
                lowVoiceSum += lowVoice * lowVoice;
                highVoiceSum += highVoice * highVoice;
                count++;
            }

            if (count == 0)
            {
                bass = mid = full = high = voiceLow = voiceHigh = 0f;
                return;
            }

            bass = (float)Math.Sqrt(bassSum / count);
            mid = (float)Math.Sqrt(midSum / count);
            full = (float)Math.Sqrt(fullSum / count);
            high = (float)Math.Sqrt(highSum / count);
            voiceLow = (float)Math.Sqrt(lowVoiceSum / count);
            voiceHigh = (float)Math.Sqrt(highVoiceSum / count);
        }

        public float Beat(float bass, float mid, float full, float gain, float dt)
        {
            _time += dt;

            if (Onset(bass, mid, full, gain, dt, 1.25f, 1.30f, out var strength))
            {
                _flash = Math.Max(_flash, strength);
                _holdUntil = _time + 0.08f;
            }
            else if (_time >= _holdUntil)
            {
                _flash = Math.Max(0f, _flash - dt * 5f);
            }

            return _flash;
        }

        /// <summary>
        /// One attack detector, shared by Beat and Vibe. The strength is how far this step jumped
        /// above the band's own ~250 ms baseline, weighted towards the kick.
        /// </summary>
        private bool Onset(float bass, float mid, float full, float gain, float dt,
            float bassWeight, float midWeight, out float strength)
        {
            var live = full >= 0.0006f;
            _bassSlow += (bass - _bassSlow) * Math.Min(1f, dt / 0.25f);
            _midSlow += (mid - _midSlow) * Math.Min(1f, dt / 0.25f);

            var onset = live
                ? Math.Max(0f, bass - _bassSlow * bassWeight) +
                  Math.Max(0f, mid - _midSlow * midWeight) * 0.55f
                : 0f;

            _onsetAvg += (onset - _onsetAvg) * Math.Min(1f, dt / 2.0f);
            _onsetPeak = Math.Max(onset, _onsetPeak * MathF.Exp(-dt / 3.0f));

            var threshold = Math.Max(0.0012f, _onsetAvg * 1.8f) / gain;
            strength = 0f;

            if (onset > threshold && _time - _lastBeat >= 0.10f)
            {
                strength = Math.Clamp(
                    onset / Math.Max(_onsetPeak * 0.9f, threshold), 0.4f, 1f);
                _lastBeat = _time;
                return true;
            }

            return false;
        }

        /// <summary>
        /// pr4u's Sound Sync-Vibe, ported from KB-Breathe: three layers over discrete levels 0-4,
        /// loudest wins. The beat layer drops straight to the base level when its hold expires, so
        /// the five-step backlight goes 4 -> 0 instead of walking 4-3-2-1. Levels map 1:1 onto the
        /// 25 % steps.
        /// </summary>
        public int Vibe(float bass, float mid, float full, float high, float voiceLow,
            float voiceHigh, float gain, float dt)
        {
            var live = full >= 0.0006f;
            _time += dt;

            // Beat layer: a stricter attack test than Beat mode, so pads and steady noise do not
            // fake a hit. A hat-like attack (highs dominate, no body) belongs to the highs layer.
            var hit = Onset(bass, mid, full, gain, dt, 1.7f, 1.9f, out var strength);
            if (hit && high > 1.2f * mid && bass < 0.3f * mid) hit = false;

            if (hit)
            {
                var level = strength >= SoftHit ? 4 : 3;
                if (level >= _vibeBeatLevel || _vibeBeatHold <= 0f) _vibeBeatLevel = level;
                _vibeBeatHold = BeatHoldSeconds;
            }
            else if (_vibeBeatHold > 0f)
            {
                _vibeBeatHold = Math.Max(0f, _vibeBeatHold - dt);
                if (_vibeBeatHold <= 0f) _vibeBeatLevel = 0;
            }

            // Highs layer: a burst above the high band's own slow average (hats, cymbals, "s").
            _vibeHighSlow += (high - _vibeHighSlow) * Math.Min(1f, dt / 0.25f);
            var over = live ? Math.Max(0f, high - _vibeHighSlow * 1.4f) : 0f;
            _vibeHighAvg += (over - _vibeHighAvg) * Math.Min(1f, dt / 2.0f);
            var highThreshold = Math.Max(0.0007f, _vibeHighAvg * 2f) / gain;

            if (over > highThreshold && _time - _vibeHighLast >= HighRefractorySeconds)
            {
                _vibeHighLast = _time;
                _vibeHighHold = HighHoldSeconds;
            }
            else if (_vibeHighHold > 0f)
            {
                _vibeHighHold = Math.Max(0f, _vibeHighHold - dt);
            }

            _vibeHighLevel = _vibeHighHold > 0f ? 3 : 0;

            // Voice layer: sustained energy in 300 Hz-3.4 kHz, split by where its pitch sits. The
            // slow rise means short drum hits barely register, and the hold stops words blinking.
            var voice = MathF.Sqrt(voiceLow * voiceLow + voiceHigh * voiceHigh);
            _vibeVoiceEnv += (voice - _vibeVoiceEnv) *
                Math.Min(1f, dt / (voice > _vibeVoiceEnv ? 0.10f : 0.20f));
            _vibeFullEnv += (full - _vibeFullEnv) *
                Math.Min(1f, dt / (full > _vibeFullEnv ? 0.10f : 0.20f));

            var voiced = _vibeVoiceEnv >= 0.22f * _vibeFullEnv && _vibeVoiceEnv >= 0.003f;
            _vibeVoicePeak = _vibeVoiceEnv > _vibeVoicePeak
                ? _vibeVoiceEnv
                : Math.Max(0.004f, _vibeVoicePeak * MathF.Exp(-dt / 25f));

            var presence = voiced ? _vibeVoiceEnv / _vibeVoicePeak * gain : 0f;
            if (presence >= 0.16f)
            {
                _vibeAbove += dt;
                _vibeBelow = 0f;
            }
            else if (presence < 0.08f)
            {
                _vibeBelow += dt;
                _vibeAbove = 0f;
            }
            else
            {
                _vibeAbove = _vibeBelow = 0f;
            }

            if (!_vibeVoiceOn && _vibeAbove >= 0.04f) _vibeVoiceOn = true;
            else if (_vibeVoiceOn && _vibeBelow >= 0.18f) _vibeVoiceOn = false;
            if (!live)
            {
                _vibeVoiceOn = false;
                _vibeAbove = 0f;
            }

            if (_vibeVoiceOn && voice > 0.003f)
            {
                var pitch = voiceHigh / (voiceLow + voiceHigh + 1e-6f);
                _vibePitch += (pitch - _vibePitch) * Math.Min(1f, dt / 0.20f);
                _vibePitchCentre += (_vibePitch - _vibePitchCentre) * Math.Min(1f, dt / 5.0f);

                // Hysteresis around the song's own pitch centre, so one syllable cannot flip it.
                var centre = Math.Clamp(_vibePitchCentre, 0.36f, 0.44f);
                if (_vibeHighPitch && _vibePitch < centre - 0.025f) _vibeHighPitch = false;
                else if (!_vibeHighPitch && _vibePitch > centre + 0.025f) _vibeHighPitch = true;
            }

            var voiceLevel = _vibeVoiceOn ? (_vibeHighPitch ? 2 : 1) : 0;

            // Loudest layer wins. Rises are instant so hits land on time; falls wait a minimum
            // dwell so the light never chatters.
            var target = Math.Max(_vibeBeatLevel, Math.Max(_vibeHighLevel, voiceLevel));
            if (!live && _vibeBeatHold <= 0f) target = 0;

            if (target > _vibeLevel || (target < _vibeLevel && _vibeAge >= MinDwellSeconds))
            {
                _vibeLevel = target;
                _vibeAge = 0f;
            }
            else
            {
                _vibeAge += dt;
            }

            return _vibeLevel;
        }

        public float Overall(float bass, float full, float gain, float dt)
        {
            var loudness = full < 0.0006f ? 0f : bass * 2.1f + full * 0.55f;

            _hi = Math.Max(loudness, _hi * MathF.Exp(-dt / 3.0f));
            if (loudness < _lo) _lo = loudness;
            else _lo += (loudness - _lo) * Math.Min(1f, dt / 8.0f);

            var range = Math.Max(_hi - _lo, Math.Max(0.0006f, _hi * 0.25f));
            var normalized = Math.Clamp((loudness - _lo) / range, 0f, 1f) * gain;
            if (normalized > 1f) normalized = 1f;

            if (normalized > _env)
                _env += (normalized - _env) * Math.Min(1f, dt / 0.035f);
            else
                _env = Math.Max(0f, _env - dt * 2.0f);

            return _env;
        }
    }

    private sealed class SpectrumSource : IDisposable
    {
        private const int Shared = 0;
        private const uint Loopback = 0x00020000;
        private const uint Silent = 0x0002;
        private const int RingLength = SpectrumAnalyzer.Size * 2;

        private IMMDevice? _device;
        private IAudioClient? _client;
        private IAudioCaptureClient? _capture;
        private IntPtr _format;
        private int _channels;
        private int _bits;
        private readonly float[] _ring = new float[RingLength];
        private int _write;
        private int _count;
        private float[] _packet = new float[4096];
        private short[] _packet16 = new short[4096];
        private byte[] _packet24 = new byte[12288];

        public int SampleRate { get; private set; }

        /// <summary>The endpoint the capture opened, for the diagnostics bundle.</summary>
        public string EndpointId { get; private set; } = "";

        /// <summary>True when the last <see cref="Read"/> met an error rather than silence.</summary>
        public bool ReadFailed { get; private set; }

        public static SpectrumSource? TryCreate()
        {
            var endpoints = RenderEndpoints();
            for (var index = 0; index < endpoints.Count; index++)
            {
                var source = TryOpen(endpoints[index].Device, endpoints[index].Id);
                if (source == null) continue;

                for (var rest = index + 1; rest < endpoints.Count; rest++)
                    ReleaseCom(endpoints[rest].Device);
                return source;
            }

            return null;
        }

        /// <summary>Opens loopback capture on one endpoint; a successful source owns the device.</summary>
        private static SpectrumSource? TryOpen(IMMDevice device, string id)
        {
            var source = new SpectrumSource { _device = device, EndpointId = id };
            try
            {
                var iid = typeof(IAudioClient).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var instance) != 0 ||
                    instance is not IAudioClient client)
                    throw new InvalidOperationException("No audio client.");

                source._client = client;
                if (client.GetMixFormat(out var format) != 0 || format == IntPtr.Zero)
                    throw new InvalidOperationException("No mix format.");

                source._format = format;
                var wave = Marshal.PtrToStructure<WaveFormatEx>(format);
                source._channels = Math.Max(1, (int)wave.Channels);
                source.SampleRate = (int)wave.SamplesPerSec;
                source._bits = wave.BitsPerSample;
                if (source._bits is not (16 or 24 or 32) || source.SampleRate <= 0)
                    throw new InvalidOperationException($"Unsupported sample format ({source._bits}-bit).");

                if (client.Initialize(Shared, Loopback, 1_000_000, 0, format, IntPtr.Zero) != 0)
                    throw new InvalidOperationException("Loopback initialise failed.");

                var captureIid = typeof(IAudioCaptureClient).GUID;
                if (client.GetService(ref captureIid, out var capture) != 0 || capture == null)
                    throw new InvalidOperationException("No capture client.");

                source._capture = capture;

                if (client.Start() != 0)
                    throw new InvalidOperationException("Loopback start failed.");

                return source;
            }
            catch (Exception ex)
            {
                // Keep the full exception once: the type alone does not say which call failed.
                WarnOnce(
                    "loopback:" + id + ":" + ex.Message,
                    $"Spectrum sync: {id} refused loopback capture ({ex.GetType().Name}: {ex.Message}).",
                    ex);
                source.Dispose();
                return null;
            }
        }

        /// <summary>Drains the loopback packets and fills <paramref name="destination"/> with the latest mono samples.</summary>
        public bool Read(float[] destination)
        {
            if (_capture == null) return false;

            ReadFailed = false;
            var appended = false;
            while (true)
            {
                if (_capture.GetNextPacketSize(out var frameCount) != 0)
                {
                    // A disconnected endpoint invalidates the client; the HRESULT stays until it is
                    // reopened, so the caller needs to know rather than read silence for ever.
                    ReadFailed = true;
                    break;
                }

                if (frameCount == 0) break;

                if (_capture.GetBuffer(out var data, out var count, out var flags, out _, out _) != 0)
                {
                    ReadFailed = true;
                    break;
                }

                try
                {
                    if ((flags & Silent) != 0 || data == IntPtr.Zero)
                        AppendSilence(count);
                    else
                        Append(data, count);
                    appended = true;
                }
                finally
                {
                    _capture.ReleaseBuffer(count);
                }
            }

            var start = (_write - destination.Length + RingLength) % RingLength;
            for (var i = 0; i < destination.Length; i++)
                destination[i] = _count >= destination.Length ? _ring[(start + i) % RingLength] : 0f;

            return appended;
        }

        private void Append(IntPtr data, uint frameCount)
        {
            var samples = (int)frameCount * _channels;
            if (samples <= 0) return;

            if (_packet.Length < samples) _packet = new float[samples];
            if (_packet16.Length < samples) _packet16 = new short[samples];

            if (_bits == 32) Marshal.Copy(data, _packet, 0, samples);
            else if (_bits == 16)
            {
                Marshal.Copy(data, _packet16, 0, samples);
                for (var i = 0; i < samples; i++) _packet[i] = _packet16[i] / 32768f;
            }
            else
            {
                // 24-bit packed: the same sign-extended conversion pr4u's capture uses.
                var bytes = samples * 3;
                if (_packet24.Length < bytes) _packet24 = new byte[bytes];
                Marshal.Copy(data, _packet24, 0, bytes);
                for (var i = 0; i < samples; i++)
                {
                    var o = i * 3;
                    var value = (_packet24[o] << 8) | (_packet24[o + 1] << 16) | (_packet24[o + 2] << 24);
                    _packet[i] = value / 2147483648f;
                }
            }

            var frames = (int)frameCount;
            for (var frame = 0; frame < frames; frame++)
            {
                var sum = 0f;
                var offset = frame * _channels;
                for (var channel = 0; channel < _channels; channel++)
                    sum += _packet[offset + channel];
                AppendSample(sum / _channels);
            }
        }

        private void AppendSilence(uint frameCount)
        {
            for (var i = 0; i < frameCount; i++) AppendSample(0f);
        }

        private void AppendSample(float sample)
        {
            _ring[_write] = sample;
            _write = (_write + 1) % RingLength;
            if (_count < RingLength) _count++;
        }

        public void Dispose()
        {
            try { _client?.Stop(); } catch { }
            Release(_capture);
            Release(_client);
            Release(_device);
            _capture = null;
            _client = null;
            _device = null;

            if (_format != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(_format);
                _format = IntPtr.Zero;
            }
        }

        private static void Release(object? instance)
        {
            if (instance != null && Marshal.IsComObject(instance))
            {
                try { Marshal.ReleaseComObject(instance); } catch { }
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormatEx
        {
            public ushort FormatTag;
            public ushort Channels;
            public uint SamplesPerSec;
            public uint AvgBytesPerSec;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort ExtraSize;
        }

    }

    private sealed class ScreenCapture : IDisposable
    {
        private readonly int _width;
        private readonly int _height;
        private readonly byte[] _buffer;
        private IntPtr _dc;
        private IntPtr _bitmap;
        private IntPtr _previous;
        private IntPtr _bits;
        private bool _failed;

        public ScreenCapture(int width, int height)
        {
            _width = width;
            _height = height;
            _buffer = new byte[width * height * 4];

            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0,
                    SizeImage = width * height * 4
                }
            };

            _dc = CreateCompatibleDC(IntPtr.Zero);
            if (_dc == IntPtr.Zero)
            {
                _failed = true;
                return;
            }

            _bitmap = CreateDIBSection(_dc, ref info, 0, out _bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                _failed = true;
                return;
            }

            _previous = SelectObject(_dc, _bitmap);
            SetStretchBltMode(_dc, HalfTone);
            SetBrushOrgEx(_dc, 0, 0, IntPtr.Zero);
        }

        public bool TryCapture(out byte[] pixels)
        {
            pixels = _buffer;
            if (_failed) return false;

            var screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return false;

            try
            {
                var width = GetSystemMetrics(ScreenWidth);
                var height = GetSystemMetrics(ScreenHeight);
                if (width <= 0 || height <= 0) return false;

                if (!StretchBlt(_dc, 0, 0, _width, _height,
                        screen, 0, 0, width, height, SourceCopy))
                    return false;

                Marshal.Copy(_bits, _buffer, 0, _buffer.Length);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public void Dispose()
        {
            if (_dc == IntPtr.Zero) return;

            if (_previous != IntPtr.Zero) SelectObject(_dc, _previous);
            if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
            DeleteDC(_dc);
            _dc = IntPtr.Zero;
            _bitmap = IntPtr.Zero;
            _bits = IntPtr.Zero;
        }

        private const int ScreenWidth = 0;
        private const int ScreenHeight = 1;
        private const int HalfTone = 4;
        private const uint SourceCopy = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public int Size;
            public int Width;
            public int Height;
            public short Planes;
            public short BitCount;
            public int Compression;
            public int SizeImage;
            public int XPelsPerMeter;
            public int YPelsPerMeter;
            public int ColorsUsed;
            public int ColorsImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfo
        {
            public BitmapInfoHeader Header;
            public uint Color;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(
            IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern bool StretchBlt(
            IntPtr destination, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint rop);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
    }
}
