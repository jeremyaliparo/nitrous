using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Localization;
using Nitrous.Managers;

using Button = System.Windows.Controls.Button;
using Slider = System.Windows.Controls.Slider;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;
using Brushes = System.Windows.Media.Brushes;

namespace Nitrous.Ui;

/// <summary>
/// The CPU power limits card: staged sliders, per-profile learned ceilings, live readout, and
/// Apply/Reset for both Intel (PL1/PL2 via MSR 0x610 + MCHBAR 0x59A0) and AMD (PPT/EDC/TDC via
/// RyzenSMU mailboxes and power table). Shared by the desktop SILICON page and compact Setup.
/// </summary>
internal sealed class CpuPowerLimitsSection
{
    /// <summary>The controls this section drives. The host owns the markup.</summary>
    public sealed record Controls(
        FrameworkElement Card,
        TextBlock SustainedTitle,
        Slider Sustained,
        TextBlock SustainedValue,
        TextBlock SustainedFloor,
        TextBlock SustainedCeiling,
        FrameworkElement BurstRow,
        TextBlock BurstTitle,
        Slider Burst,
        TextBlock BurstValue,
        TextBlock BurstFloor,
        TextBlock BurstCeiling,
        FrameworkElement TdcRow,
        Slider Tdc,
        TextBlock TdcValue,
        TextBlock TdcFloor,
        TextBlock TdcCeiling,
        TextBlock Summary,
        TextBlock Status,
        Border StatusBox,
        TextBlock Caption,
        Button Apply,
        Button Reset,
        TextBlock? SustainedHint = null,
        TextBlock? BurstHint = null,
        TextBox? SustainedInput = null,
        TextBox? BurstInput = null,
        TextBox? TdcInput = null,
        TextBlock? SustainedUnit = null,
        TextBlock? BurstUnit = null,
        TextBlock? TdcUnit = null);

    private readonly Dispatcher _dispatcher;
    private readonly Controls _ui;
    private readonly bool _showWhenUnsupported;

    private bool _updating = true;
    private bool _prepared;
    private bool _preview;
    private CpuPowerCap.Limits? _intelCeiling;
    private CpuPowerCap.AmdCeiling? _amdCeiling;
    private string? _message;
    private PowerProfile _profile;
    private (PowerProfile Mode, bool OnBattery)? _key;
    private int _amdRecoveryAttempts;

    /// <summary>A greyed AMD card retries a few times on its own, so a slow SMU wake recovers.</summary>
    private void ScheduleAmdRecovery()
    {
        if (_amdRecoveryAttempts >= 3 || _dispatcher.HasShutdownStarted) return;
        _amdRecoveryAttempts++;

        _ = Task.Run(async () =>
        {
            await Task.Delay(2000);
            if (_dispatcher.HasShutdownStarted) return;
            try { await _dispatcher.InvokeAsync(() => Refresh(_profile, force: true)); }
            catch (InvalidOperationException) { }
        });
    }

    /// <param name="showWhenUnsupported">
    /// True keeps the card visible on a machine that cannot use it, with an explanation. The compact
    /// dashboard hides it instead, because there it would be the only empty card on the page.
    /// </param>
    public CpuPowerLimitsSection(Dispatcher dispatcher, Controls ui, bool showWhenUnsupported)
    {
        _dispatcher = dispatcher;
        _ui = ui;
        _showWhenUnsupported = showWhenUnsupported;
    }

    /// <summary>
    /// Shows the card with the reason when the hardware or driver cannot support it, so the page
    /// never has a silently missing section on supported platforms.
    /// </summary>
    public void Prepare(PowerProfile profile)
    {
        _profile = profile;
        if (_preview) return;

        if (!PawnIo.HasSupportedCpu)
        {
            if (_showWhenUnsupported)
            {
                var headline = PawnIo.HasAmdCpu
                    ? Loc.T("This AMD CPU has no known SMU power-limit messages.")
                    : Loc.T("CPU power limits require an Intel or supported AMD CPU.");
                var detail = PawnIo.HasAmdCpu
                    ? AmdSmuPowerLimit.UnsupportedReason()
                    : Loc.T("This processor does not expose Intel MSR 0x610 or a mapped AMD SMU mailbox.");
                Unavailable(headline, detail);
            }
            else
            {
                _ui.Card.Visibility = Visibility.Collapsed;
            }

            _prepared = true;
            _updating = false;
            return;
        }

        ConfigureRouteChrome();
        _ui.Card.Visibility = Visibility.Visible;

        if (!PawnIo.IsInstalled)
        {
            Unavailable(
                Loc.T("PawnIO is not installed, so these limits cannot be read."),
                Loc.T("Install PawnIO to read and write the power limits."));
            _prepared = true;
            _updating = false;
            return;
        }

        _prepared = true;
        _updating = false;
    }

    /// <summary>Capture-only helper: shows the PawnIO-not-installed state on any machine.</summary>
    public void ShowInstallNeeded()
    {
        _preview = true;
        ConfigureRouteChrome();
        Unavailable(Loc.T("PawnIO is not installed, so these limits cannot be read."), string.Empty);
    }

    /// <summary>
    /// Capture-only helper: shows the Intel card with representative numbers on any machine so
    /// documentation captures can render the sliders without hardware dependencies.
    /// </summary>
    public void ShowIntelPreview()
    {
        _preview = true;
        _updating = true;
        try
        {
            _ui.Card.Visibility = Visibility.Visible;
            _ui.SustainedTitle.Text = Loc.T("Sustained limit (PL1)");
            _ui.BurstTitle.Text = Loc.T("Burst limit (PL2)");
            _ui.BurstRow.Visibility = Visibility.Visible;
            _ui.TdcRow.Visibility = Visibility.Collapsed;
            _ui.Summary.Text = Loc.T("Balanced mode \u00b7 asks 45 W / 115 W \u00b7 register 29 W / 115 W");
            _ui.Caption.Text = Loc.T(
                "These are the active power mode's own limits. A scene with CPU tuning uses its own values " +
                "while active; these return when the scene closes. The mode's request (MCHBAR 0x59A0) and " +
                "the register the CPU holds (MSR 0x610); a cap only lowers the register, never above what " +
                "the mode asks for; Apply writes both.");
            _ui.Caption.Visibility = Visibility.Visible;
            if (_ui.SustainedHint is not null)
                _ui.SustainedHint.Text = Loc.T("This mode's own value; a scene can override it.");
            if (_ui.BurstHint is not null)
                _ui.BurstHint.Text = Loc.T("Short bursts of extra power.");

            _ui.Sustained.Minimum = CpuPowerCap.FloorWatts;
            _ui.Sustained.Maximum = 45;
            _ui.Sustained.Value = 29;

            _ui.Burst.Minimum = 29;
            _ui.Burst.Maximum = 115;
            _ui.Burst.Value = 115;

            UpdateIntelLabels(new CpuPowerCap.Limits(45, 115));
            SetEnabled(true);

            _ui.Status.Text = Loc.T("Holding 29 W sustained / 115 W burst.");
            _ui.Status.Visibility = Visibility.Visible;
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Loads this profile's request and the values in force, in the background.</summary>
    public void Refresh(PowerProfile mode, bool force = false)
    {
        if (_preview || !_prepared || !PawnIo.HasSupportedCpu) return;

        var onBattery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus !=
                        System.Windows.Forms.PowerLineStatus.Online;

        if (!force && _key == (mode, onBattery)) return;

        // A refusal describes the mode it happened in, so it should not outlive the mode.
        if (_key is { } previous && previous.Mode != mode) _message = null;

        _key = (mode, onBattery);
        _profile = mode;

        if (PawnIo.HasAmdCpu)
            RefreshAmdAsync(mode, onBattery, force);
        else
            RefreshIntelAsync(mode, onBattery, force);
    }

    private void RefreshIntelAsync(PowerProfile mode, bool onBattery, bool force)
    {
        _ = Task.Run(async () =>
        {
            // The EC applies a mode a moment after the request and MCHBAR follows it.
            await Task.Delay(force ? 100 : 1500);

            // A mode change does not rewrite the register, so a cap set in a higher mode can sit
            // above what the new mode asks for. Correct that before reading, never upward.
            if (!force && SettingsManager.Get("ManageCpuPower", 0) == 1)
                CpuPowerCap.Reassert(mode, CpuPowerCap.TuningProfile());

            var firmware = CpuPowerLimits.ReadFirmware();
            var register = CpuPowerLimits.ReadRegister();

            if (firmware is null && register is null)
            {
                await DispatchAsync(() =>
                {
                    if (_preview) return;
                    Unavailable(
                        Loc.T("PawnIO did not answer, so these limits cannot be read."),
                        Loc.T("Check that the PawnIO driver is running; the log has the reason."));
                });
                return;
            }

            var writable = CpuPowerCap.IsWritable();
            var ceilings = CpuPowerCap.Ceilings(mode);

            var source = onBattery ? "on battery" : "on AC";
            var detail = $"CPU power limits: {mode} mode {source}";
            if (firmware is { } asks)
                detail += $", MCHBAR 0x59A0 asks {asks.Pl1Watts:0} W / {asks.Pl2Watts:0} W" +
                          $"{(asks.Locked ? " (locked)" : "")}";
            if (register is { } holds)
                detail += $", MSR 0x610 holds {holds.Pl1Watts:0} W / {holds.Pl2Watts:0} W" +
                          $"{(holds.Locked ? " (locked)" : "")}";

            Logger.Info($"{detail}.");

            var agree = firmware is { } left && register is { } right &&
                        Math.Abs(left.Pl1Watts - right.Pl1Watts) < 0.5 &&
                        Math.Abs(left.Pl2Watts - right.Pl2Watts) < 0.5;

            await DispatchAsync(() =>
            {
                if (_preview) return;

                var text = Loc.F("{0} mode", Loc.T(mode.ToString()));

                if (agree && register is { } same)
                {
                    text += Loc.F(" \u00b7 {0:0} W / {1:0} W", same.Pl1Watts, same.Pl2Watts);
                }
                else
                {
                    if (firmware is { } asking)
                        text += Loc.F(" \u00b7 asks {0:0} W / {1:0} W", asking.Pl1Watts, asking.Pl2Watts);
                    if (register is { } holding)
                        text += Loc.F(" \u00b7 register {0:0} W / {1:0} W", holding.Pl1Watts, holding.Pl2Watts);
                }

                if (onBattery) text += Loc.F(" \u00b7 {0}", Loc.T("on battery"));

                _ui.Summary.Text = text;
                _ui.Card.Visibility = Visibility.Visible;
                _ui.Caption.Visibility = Visibility.Visible;

                PopulateIntel(ceilings, writable, mode);
            });
        });
    }

    private void RefreshAmdAsync(PowerProfile mode, bool onBattery, bool force)
    {
        _ = Task.Run(async () =>
        {
            // Give the EC / SMU a moment to apply the mode's own limits before sampling.
            await Task.Delay(force ? 100 : 1500);

            if (!force && SettingsManager.Get("ManageCpuPower", 0) == 1)
                CpuPowerCap.Reassert(mode, CpuPowerCap.TuningProfile());

            // A freshly woken SMU can refuse the first read; retry before declaring it unreadable.
            CpuPowerCap.AmdSnapshot? snapshot = null;
            for (var attempt = 0; attempt < 3 && snapshot is null; attempt++)
            {
                if (attempt > 0) await Task.Delay(300);
                snapshot = CpuPowerCap.ReadAmdSnapshot(mode);
            }

            if (snapshot is not { } snap)
            {
                _key = null;
                ScheduleAmdRecovery();
                await DispatchAsync(() =>
                {
                    if (_preview) return;
                    Unavailable(
                        Loc.T("PawnIO did not answer, so these limits cannot be read."),
                        Loc.T("Check that the PawnIO driver is running; the log has the reason."));
                });
                return;
            }

            _amdRecoveryAttempts = 0;

            var source = onBattery ? "on battery" : "on AC";
            Logger.Info(
                $"CPU power limits (AMD SMU): {mode} mode {source}, " +
                $"PPT {snap.Live.PptWatts} W (ceiling {snap.Ceiling.FastWatts} W)" +
                (snap.Ceiling.EdcAmps > 0 ? $", EDC {snap.Live.EdcAmps} A (ceiling {snap.Ceiling.EdcAmps} A)" : "") +
                (snap.Ceiling.TdcAmps > 0 ? $", TDC {snap.Live.TdcAmps} A (ceiling {snap.Ceiling.TdcAmps} A)" : "") +
                $" [table 0x{snap.Table.Version:X}].");

            await DispatchAsync(() =>
            {
                if (_preview) return;

                var text = Loc.F("{0} mode \u00b7 {1} W PPT", Loc.T(mode.ToString()), snap.Live.PptWatts);
                if (snap.Ceiling.EdcAmps > 0) text += Loc.F(" \u00b7 {0} A EDC", snap.Live.EdcAmps);
                if (snap.Ceiling.TdcAmps > 0) text += Loc.F(" \u00b7 {0} A TDC", snap.Live.TdcAmps);
                if (onBattery) text += Loc.F(" \u00b7 {0}", Loc.T("on battery"));
                if (!string.IsNullOrEmpty(AmdSmuPowerLimit.ChipName))
                    text += Loc.F(" \u00b7 {0}", AmdSmuPowerLimit.ChipName);

                _ui.Summary.Text = text;
                _ui.Card.Visibility = Visibility.Visible;
                _ui.Caption.Visibility = Visibility.Visible;

                PopulateAmd(snap, mode, onBattery);
            });
        });
    }

    /// <summary>On Intel, PL1 above PL2 is invalid so raising sustained pushes burst with it.</summary>
    public void OnSustainedChanged()
    {
        if (_updating || !_prepared) return;

        if (PawnIo.HasAmdCpu)
        {
            UpdateAmdLabels(_amdCeiling);
            return;
        }

        _ui.Burst.Minimum = _ui.Sustained.Value;
        UpdateIntelLabels(_intelCeiling);
    }

    public void OnBurstChanged()
    {
        if (_updating || !_prepared) return;

        if (PawnIo.HasAmdCpu)
            UpdateAmdLabels(_amdCeiling);
        else
            UpdateIntelLabels(_intelCeiling);
    }

    public void OnTdcChanged()
    {
        if (_updating || !_prepared) return;
        if (PawnIo.HasAmdCpu) UpdateAmdLabels(_amdCeiling);
    }

    internal static bool TryParseLimitValue(string? text, double minimum, double maximum, out int value)
    {
        value = 0;
        if (maximum < minimum || string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (trimmed.EndsWith("W", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("A", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^1].Trim();
        }
        if (trimmed.StartsWith("+", StringComparison.Ordinal))
            trimmed = trimmed[1..].Trim();
        if (trimmed.Length == 0) return false;

        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return false;

        var lo = (int)Math.Ceiling(minimum);
        var hi = (int)Math.Floor(maximum);
        if (hi < lo) return false;

        value = Math.Clamp(parsed, lo, hi);
        return true;
    }

    public void CommitSustainedInput(string? text) =>
        CommitSliderInput(_ui.Sustained, _ui.SustainedInput, text, OnSustainedChanged);

    public void CommitBurstInput(string? text) =>
        CommitSliderInput(_ui.Burst, _ui.BurstInput, text, OnBurstChanged);

    public void CommitTdcInput(string? text) =>
        CommitSliderInput(_ui.Tdc, _ui.TdcInput, text, OnTdcChanged);

    private void CommitSliderInput(Slider slider, TextBox? input, string? text, Action onChanged)
    {
        if (_updating || !_prepared || !slider.IsEnabled) return;

        if (TryParseLimitValue(text, slider.Minimum, slider.Maximum, out var parsed))
        {
            slider.Value = parsed;
            onChanged();
        }

        if (input is not null)
            input.Text = $"{(int)Math.Round(slider.Value)}";
    }

    public async Task ApplyAsync() => await ApplyCurrentAsync();

    /// <summary>
    /// Returns limits to this mode's own learned values and clears the saved cap for the profile.
    /// </summary>
    public async Task ResetAsync()
    {
        if (SettingsManager.Get("ManageCpuPower", 0) != 1) return;
        // Overlay stays up until the hardware write and save below have landed; CommitCpu then
        // keeps those values instead of EndCpu restoring the pre-scene snapshot over them.
        SceneStore.TouchSavedAt();

        if (_updating) return;

        if (PawnIo.HasAmdCpu)
        {
            if (_amdCeiling is not { } amdMode) return;

            _updating = true;
            try
            {
                var minPpt = Math.Min(CpuPowerCap.FloorWatts, amdMode.FastWatts);
                _ui.Sustained.Minimum = minPpt;
                _ui.Sustained.Maximum = Math.Max(minPpt, amdMode.FastWatts);
                _ui.Sustained.Value = _ui.Sustained.Maximum;

                if (amdMode.EdcAmps > 0)
                {
                    var minEdc = Math.Min(CpuPowerCap.FloorAmps, amdMode.EdcAmps);
                    _ui.Burst.Minimum = minEdc;
                    _ui.Burst.Maximum = Math.Max(minEdc, amdMode.EdcAmps);
                    _ui.Burst.Value = _ui.Burst.Maximum;
                }

                if (amdMode.TdcAmps > 0)
                {
                    var minTdc = Math.Min(CpuPowerCap.FloorAmps, amdMode.TdcAmps);
                    _ui.Tdc.Minimum = minTdc;
                    _ui.Tdc.Maximum = Math.Max(minTdc, amdMode.TdcAmps);
                    _ui.Tdc.Value = _ui.Tdc.Maximum;
                }

                UpdateAmdLabels(amdMode);
            }
            finally
            {
                _updating = false;
            }

            SetEnabled(false);
            var resetResult = await Task.Run(() => CpuPowerCap.ResetAmd(_profile));
            if (resetResult.Ok)
            {
                CpuPowerCap.SaveAmdFor(_profile, 0, 0, 0);
            }

            SceneTuningOverlay.CommitCpu();
            SceneStore.TouchSavedAt();
            FinishWrite(resetResult);
            return;
        }

        if (_intelCeiling is not { } mode) return;

        _updating = true;
        try
        {
            _ui.Sustained.Minimum = CpuPowerCap.FloorWatts;
            _ui.Sustained.Maximum = Math.Max(CpuPowerCap.FloorWatts, mode.Pl1);
            _ui.Sustained.Value = _ui.Sustained.Maximum;

            _ui.Burst.Minimum = _ui.Sustained.Value;
            _ui.Burst.Maximum = Math.Max(_ui.Sustained.Value, mode.Pl2);
            _ui.Burst.Value = _ui.Burst.Maximum;

            UpdateIntelLabels(mode);
        }
        finally
        {
            _updating = false;
        }

        await ApplyCurrentAsync();
    }

    private async Task ApplyCurrentAsync()
    {
        if (SettingsManager.Get("ManageCpuPower", 0) != 1) return;
        SceneStore.TouchSavedAt();

        if (_updating) return;

        if (PawnIo.HasAmdCpu)
        {
            if (_amdCeiling is null) return;

            var ppt = (int)Math.Round(_ui.Sustained.Value);
            int? edc = _ui.BurstRow.Visibility == Visibility.Visible ? (int)Math.Round(_ui.Burst.Value) : null;
            int? tdc = _ui.TdcRow.Visibility == Visibility.Visible ? (int)Math.Round(_ui.Tdc.Value) : null;

            SetEnabled(false);

            var result = await Task.Run(() => CpuPowerCap.ApplyAmd(_profile, ppt, edc, tdc));
            if (result.Ok && CpuPowerCap.AmdCeilings(_profile) is { } ceilings)
            {
                CpuPowerCap.SaveAmdFor(
                    _profile,
                    ppt == ceilings.FastWatts ? 0 : ppt,
                    edc is null || edc.Value == ceilings.EdcAmps ? 0 : edc.Value,
                    tdc is null || tdc.Value == ceilings.TdcAmps ? 0 : tdc.Value);
                SceneStore.TouchSavedAt();
            }

            SceneTuningOverlay.CommitCpu();
            SceneStore.TouchSavedAt();
            FinishWrite(result);
            return;
        }

        if (_intelCeiling is null) return;

        var sustained = (int)Math.Round(_ui.Sustained.Value);
        var burst = (int)Math.Round(_ui.Burst.Value);

        SetEnabled(false);

        var intelResult = await Task.Run(() => CpuPowerCap.Apply(_profile, sustained, burst));

        if (intelResult.Ok && CpuPowerCap.Ceilings(_profile) is { } intelCeilings)
        {
            CpuPowerCap.SaveFor(_profile,
                sustained == intelCeilings.Pl1 ? 0 : sustained,
                burst == intelCeilings.Pl2 ? 0 : burst);
            SceneStore.TouchSavedAt();
        }

        SceneTuningOverlay.CommitCpu();
        SceneStore.TouchSavedAt();
        FinishWrite(intelResult);
    }

    private void FinishWrite(CpuPowerCap.Result result)
    {
        if (_dispatcher.HasShutdownStarted) return;

        _message = result.Ok ? null : result.Message;
        _ui.Status.Text = result.Message;
        _ui.Status.Visibility = Visibility.Visible;

        if (_key is { } key) Refresh(key.Mode, force: true);
        else SetEnabled(true);
    }

    private void ConfigureRouteChrome()
    {
        if (PawnIo.HasAmdCpu)
        {
            _ui.SustainedTitle.Text = Loc.T("Package power (PPT)");
            _ui.BurstTitle.Text = Loc.T("Peak current (EDC)");
            _ui.BurstRow.Visibility = Visibility.Collapsed;
            _ui.TdcRow.Visibility = Visibility.Collapsed;
            _ui.Caption.Text = Loc.T(
                "These are the active power mode's own limits. A scene with CPU tuning uses its own values " +
                "while active; these return when the scene closes. Package power (PPT) and VRM current " +
                "limits (EDC / TDC) via the AMD SMU (PawnIO); a cap only lowers the limit, never above what " +
                "this mode reports.");
            if (_ui.SustainedHint is not null)
                _ui.SustainedHint.Text = Loc.T("This mode's own value; a scene can override it.");
            if (_ui.BurstHint is not null)
                _ui.BurstHint.Text = Loc.T("Peak VRM current limit.");
        }
        else
        {
            _ui.SustainedTitle.Text = Loc.T("Sustained limit (PL1)");
            _ui.BurstTitle.Text = Loc.T("Burst limit (PL2)");
            _ui.BurstRow.Visibility = Visibility.Visible;
            _ui.TdcRow.Visibility = Visibility.Collapsed;
            _ui.Caption.Text = Loc.T(
                "These are the active power mode's own limits. A scene with CPU tuning uses its own values " +
                "while active; these return when the scene closes. The mode's request (MCHBAR 0x59A0) and " +
                "the register the CPU holds (MSR 0x610); a cap only lowers the register, never above what " +
                "the mode asks for; Apply writes both.");
            if (_ui.SustainedHint is not null)
                _ui.SustainedHint.Text = Loc.T("This mode's own value; a scene can override it.");
            if (_ui.BurstHint is not null)
                _ui.BurstHint.Text = Loc.T("Short bursts of extra power.");
        }
    }

    private void PopulateIntel(CpuPowerCap.Limits? ceilings, bool writable, PowerProfile profile)
    {
        _profile = profile;
        _updating = true;

        try
        {
            if (ceilings is not { } mode)
            {
                _intelCeiling = null;
                SetEnabled(false);
                return;
            }

            _intelCeiling = mode;
            _ui.BurstRow.Visibility = Visibility.Visible;
            _ui.TdcRow.Visibility = Visibility.Collapsed;

            var saved = CpuPowerCap.SavedFor(CpuPowerCap.TuningProfile());
            var applied = CpuPowerCap.Applied() ?? mode;

            // The sliders reach up to the mode's request, but never hide a value the register or the
            // saved cap already holds while that request has dipped below it.
            var sustainedCeiling = Math.Max(CpuPowerCap.FloorWatts,
                Math.Max(Math.Min(mode.Pl1, mode.Pl2), Math.Max(saved.Pl1, applied.Pl1)));
            var burstCeiling = Math.Max(sustainedCeiling, Math.Max(mode.Pl2, Math.Max(saved.Pl2, applied.Pl2)));

            var sustained = Math.Clamp(saved.Pl1 > 0 ? saved.Pl1 : applied.Pl1,
                CpuPowerCap.FloorWatts, sustainedCeiling);
            var burst = Math.Clamp(saved.Pl2 > 0 ? saved.Pl2 : applied.Pl2,
                Math.Max(CpuPowerCap.FloorWatts, sustained), burstCeiling);

            _ui.Sustained.Minimum = CpuPowerCap.FloorWatts;
            _ui.Sustained.Maximum = sustainedCeiling;
            _ui.Sustained.Value = sustained;

            _ui.Burst.Minimum = sustained;
            _ui.Burst.Maximum = burstCeiling;
            _ui.Burst.Value = burst;

            UpdateIntelLabels(mode);

            SetEnabled(writable);

            _ui.Status.Text = !writable
                ? Loc.T("The firmware has locked the power limit until the next reboot.")
                : _message
                  ?? (applied.Pl1 == mode.Pl1 && applied.Pl2 == mode.Pl2
                      ? Loc.T("Following this mode's own limits.")
                      : Loc.F("Holding {0} W sustained / {1} W burst.", applied.Pl1, applied.Pl2));
            _ui.Status.Visibility = _ui.Status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }
    }

    private void PopulateAmd(CpuPowerCap.AmdSnapshot snap, PowerProfile profile, bool onBattery)
    {
        _profile = profile;
        _updating = true;

        try
        {
            var ceiling = snap.Ceiling;
            if (ceiling.FastWatts <= 0)
            {
                _amdCeiling = null;
                SetEnabled(false);
                return;
            }

            _amdCeiling = ceiling;

            var saved = CpuPowerCap.SavedAmdFor(CpuPowerCap.TuningProfile());
            var live = snap.Live;

            var pptMin = Math.Min(CpuPowerCap.FloorWatts, ceiling.FastWatts);
            var pptMax = Math.Max(pptMin, Math.Max(ceiling.FastWatts, Math.Max(saved.PptWatts, live.PptWatts)));
            var ppt = Math.Clamp(saved.PptWatts > 0 ? saved.PptWatts : live.PptWatts, pptMin, pptMax);

            _ui.Sustained.Minimum = pptMin;
            _ui.Sustained.Maximum = pptMax;
            _ui.Sustained.Value = ppt;

            if (ceiling.EdcAmps > 0)
            {
                _ui.BurstRow.Visibility = Visibility.Visible;
                var edcMin = Math.Min(CpuPowerCap.FloorAmps, ceiling.EdcAmps);
                var edcMax = Math.Max(edcMin, Math.Max(ceiling.EdcAmps, Math.Max(saved.EdcAmps, live.EdcAmps)));
                var edc = Math.Clamp(saved.EdcAmps > 0 ? saved.EdcAmps : live.EdcAmps, edcMin, edcMax);

                _ui.Burst.Minimum = edcMin;
                _ui.Burst.Maximum = edcMax;
                _ui.Burst.Value = edc;
            }
            else
            {
                _ui.BurstRow.Visibility = Visibility.Collapsed;
            }

            if (ceiling.TdcAmps > 0)
            {
                _ui.TdcRow.Visibility = Visibility.Visible;
                var tdcMin = Math.Min(CpuPowerCap.FloorAmps, ceiling.TdcAmps);
                var tdcMax = Math.Max(tdcMin, Math.Max(ceiling.TdcAmps, Math.Max(saved.TdcAmps, live.TdcAmps)));
                var tdc = Math.Clamp(saved.TdcAmps > 0 ? saved.TdcAmps : live.TdcAmps, tdcMin, tdcMax);

                _ui.Tdc.Minimum = tdcMin;
                _ui.Tdc.Maximum = tdcMax;
                _ui.Tdc.Value = tdc;
            }
            else
            {
                _ui.TdcRow.Visibility = Visibility.Collapsed;
            }

            UpdateAmdLabels(ceiling);
            SetEnabled(true);

            var atCeiling = live.PptWatts == ceiling.FastWatts &&
                            (ceiling.EdcAmps <= 0 || live.EdcAmps == ceiling.EdcAmps) &&
                            (ceiling.TdcAmps <= 0 || live.TdcAmps == ceiling.TdcAmps);

            var holding = Loc.F("Holding {0} W PPT", live.PptWatts) +
                          (ceiling.EdcAmps > 0 ? Loc.F(" / {0} A EDC", live.EdcAmps) : "") +
                          (ceiling.TdcAmps > 0 ? Loc.F(" / {0} A TDC", live.TdcAmps) : "") + ".";

            var status = _message ?? (atCeiling ? Loc.T("Following this mode's own limits.") : holding);

            // The EC can hold the platform far below this mode's ceiling on a weak source (a 100 W
            // USB-C PD brick reads adapter status 4 and 35 W PPT against a 125 W ceiling). Say so,
            // because "Holding 35 W" otherwise looks like Nitrous chose the number.
            var sourceLimited = DashboardViewModel.ChargerLimitsDevice(
                !onBattery,
                AcerCapabilitiesProvider.CachedAdapterStatus,
                live.PptWatts,
                ceiling.FastWatts);

            if (sourceLimited)
            {
                var chargerLimited = Loc.T("The charger is limiting it.");
                status = status.Length > 0 ? status + " " + chargerLimited : chargerLimited;
            }

            _ui.Status.Text = status;
            _ui.Status.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (sourceLimited)
            {
                _ui.Status.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
                _ui.StatusBox.SetResourceReference(Border.BorderBrushProperty, "WarnBrush");
                _ui.StatusBox.SetResourceReference(Border.BackgroundProperty, "WarnSoftBrush");
                _ui.StatusBox.Padding = new Thickness(6, 4, 6, 4);
                _ui.Status.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                _ui.Status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                _ui.StatusBox.BorderBrush = Brushes.Transparent;
                _ui.StatusBox.Background = Brushes.Transparent;
                _ui.StatusBox.Padding = default;
                _ui.Status.FontWeight = FontWeights.Normal;
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void UpdateIntelLabels(CpuPowerCap.Limits? mode)
    {
        var sustained = (int)Math.Round(_ui.Sustained.Value);
        var burst = (int)Math.Round(_ui.Burst.Value);

        _ui.SustainedValue.Text = $"{sustained} W";
        _ui.BurstValue.Text = $"{burst} W";
        if (_ui.SustainedInput is not null) _ui.SustainedInput.Text = $"{sustained}";
        if (_ui.SustainedUnit is not null) _ui.SustainedUnit.Text = "W";
        if (_ui.BurstInput is not null) _ui.BurstInput.Text = $"{burst}";
        if (_ui.BurstUnit is not null) _ui.BurstUnit.Text = "W";

        _ui.SustainedFloor.Text = $"{CpuPowerCap.FloorWatts} W";
        _ui.BurstFloor.Text = $"{sustained} W";

        // Only call the top "this mode" when it really is the mode's request.
        var top = (int)Math.Round(_ui.Sustained.Maximum);
        _ui.SustainedCeiling.Text = mode?.Pl1 == top ? Loc.F("{0} W \u00b7 this mode", top) : $"{top} W";
        _ui.BurstCeiling.Text = $"{Math.Round(_ui.Burst.Maximum)} W";
    }

    private void UpdateAmdLabels(CpuPowerCap.AmdCeiling? mode)
    {
        var ppt = (int)Math.Round(_ui.Sustained.Value);
        _ui.SustainedValue.Text = $"{ppt} W";
        if (_ui.SustainedInput is not null) _ui.SustainedInput.Text = $"{ppt}";
        if (_ui.SustainedUnit is not null) _ui.SustainedUnit.Text = "W";
        _ui.SustainedFloor.Text = $"{Math.Round(_ui.Sustained.Minimum)} W";
        var pptTop = (int)Math.Round(_ui.Sustained.Maximum);
        _ui.SustainedCeiling.Text = mode?.FastWatts == pptTop ? Loc.F("{0} W \u00b7 this mode", pptTop) : $"{pptTop} W";

        if (_ui.BurstRow.Visibility == Visibility.Visible)
        {
            var edc = (int)Math.Round(_ui.Burst.Value);
            _ui.BurstValue.Text = $"{edc} A";
            if (_ui.BurstInput is not null) _ui.BurstInput.Text = $"{edc}";
            if (_ui.BurstUnit is not null) _ui.BurstUnit.Text = "A";
            _ui.BurstFloor.Text = $"{Math.Round(_ui.Burst.Minimum)} A";
            var edcTop = (int)Math.Round(_ui.Burst.Maximum);
            _ui.BurstCeiling.Text = mode?.EdcAmps == edcTop ? Loc.F("{0} A \u00b7 this mode", edcTop) : $"{edcTop} A";
        }

        if (_ui.TdcRow.Visibility == Visibility.Visible)
        {
            var tdc = (int)Math.Round(_ui.Tdc.Value);
            _ui.TdcValue.Text = $"{tdc} A";
            if (_ui.TdcInput is not null) _ui.TdcInput.Text = $"{tdc}";
            if (_ui.TdcUnit is not null) _ui.TdcUnit.Text = "A";
            _ui.TdcFloor.Text = $"{Math.Round(_ui.Tdc.Minimum)} A";
            var tdcTop = (int)Math.Round(_ui.Tdc.Maximum);
            _ui.TdcCeiling.Text = mode?.TdcAmps == tdcTop ? Loc.F("{0} A \u00b7 this mode", tdcTop) : $"{tdcTop} A";
        }
    }

    private void SetEnabled(bool enabled)
    {
        _ui.Sustained.IsEnabled = enabled;
        _ui.Burst.IsEnabled = enabled;
        _ui.Tdc.IsEnabled = enabled;
        if (_ui.SustainedInput is not null) _ui.SustainedInput.IsEnabled = enabled;
        if (_ui.BurstInput is not null) _ui.BurstInput.IsEnabled = enabled;
        if (_ui.TdcInput is not null) _ui.TdcInput.IsEnabled = enabled;
        _ui.Apply.IsEnabled = enabled;
        _ui.Reset.IsEnabled = enabled;
    }

    private void Unavailable(string text, string hint)
    {
        _updating = true;
        try
        {
            _ui.Card.Visibility = Visibility.Visible;
            _ui.Summary.Text = hint;
            _ui.Caption.Visibility = Visibility.Collapsed;

            _intelCeiling = null;
            _amdCeiling = null;
            SetEnabled(false);
            _ui.SustainedValue.Text = "\u2014";
            _ui.BurstValue.Text = "\u2014";
            _ui.TdcValue.Text = "\u2014";
            if (_ui.SustainedInput is not null) _ui.SustainedInput.Text = "\u2014";
            if (_ui.BurstInput is not null) _ui.BurstInput.Text = "\u2014";
            if (_ui.TdcInput is not null) _ui.TdcInput.Text = "\u2014";

            // The headline goes on the status line so it reads before the explanation.
            _ui.Status.Text = text;
            _ui.Status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }
    }

    private async Task DispatchAsync(Action action)
    {
        try
        {
            await _dispatcher.InvokeAsync(action);
        }
        catch (InvalidOperationException)
        {
            // The window closed while the read was in flight.
        }
    }
}
