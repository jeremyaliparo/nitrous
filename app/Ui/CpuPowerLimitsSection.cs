using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Managers;

using Button = System.Windows.Controls.Button;
using Slider = System.Windows.Controls.Slider;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Nitrous.Ui;

/// <summary>
/// The CPU power limits card: PL1 and PL2 as staged sliders, the per-profile ceiling, the register
/// line and Apply/Reset. Written for the desktop SILICON page; the compact dashboard still carries
/// its own copy of this logic on its Setup page, which is why the two are separate for now.
///
/// The protocol is the one proven on Intel Nitros: the mode's request lives in MCHBAR 0x59A0, the
/// register the CPU holds is MSR 0x610, a cap only ever lowers the register, and PL2 can never sit
/// below PL1. On a machine without an Intel CPU the card still appears - it says why it is empty
/// rather than vanishing.
/// </summary>
internal sealed class CpuPowerLimitsSection
{
    /// <summary>The controls this section drives. The host owns the markup.</summary>
    public sealed record Controls(
        FrameworkElement Card,
        Slider Sustained,
        Slider Burst,
        TextBlock SustainedValue,
        TextBlock BurstValue,
        TextBlock SustainedFloor,
        TextBlock BurstFloor,
        TextBlock SustainedCeiling,
        TextBlock BurstCeiling,
        TextBlock Summary,
        TextBlock Status,
        TextBlock Caption,
        Button Apply,
        Button Reset);

    private readonly Dispatcher _dispatcher;
    private readonly Controls _ui;
    private readonly bool _showWhenUnsupported;

    private bool _updating = true;
    private bool _prepared;
    private CpuPowerCap.Limits? _ceiling;
    private string? _message;
    private PowerProfile _profile;
    private (PowerProfile Mode, bool OnBattery)? _key;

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
    /// Shows the card with the reason when the hardware or the driver cannot support it, so the page
    /// never has a silently missing section.
    /// </summary>
    public void Prepare(PowerProfile profile)
    {
        _profile = profile;

        if (!PawnIo.HasIntelCpu)
        {
            if (_showWhenUnsupported)
            {
                Unavailable(
                    "CPU power limits need an Intel CPU.",
                    "MCHBAR 0x59A0 and MSR 0x610 are Intel-only registers, so there is nothing to tune on this machine.");
            }
            else
            {
                _ui.Card.Visibility = Visibility.Collapsed;
            }

            _prepared = true;
            _updating = false;
            return;
        }

        _ui.Card.Visibility = Visibility.Visible;

        if (!PawnIo.IsInstalled)
        {
            Unavailable(
                "PawnIO is not installed, so these limits cannot be read.",
                "Install PawnIO to read and write the power limits.");
            _prepared = true;
            _updating = false;
            return;
        }

        _prepared = true;
        _updating = false;
    }

    /// <summary>Loads this profile's request and the values in force, in the background.</summary>
    public void Refresh(PowerProfile mode, bool force = false)
    {
        if (!_prepared || !PawnIo.HasIntelCpu) return;

        var onBattery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus !=
                        System.Windows.Forms.PowerLineStatus.Online;

        if (!force && _key == (mode, onBattery)) return;

        // A refusal describes the mode it happened in, so it should not outlive the mode.
        if (_key is { } previous && previous.Mode != mode) _message = null;

        _key = (mode, onBattery);
        _profile = mode;

        _ = Task.Run(async () =>
        {
            // The EC applies a mode a moment after the request and MCHBAR follows it.
            await Task.Delay(1500);

            // A mode change does not rewrite the register, so a cap set in a higher mode can sit
            // above what the new mode asks for. Correct that before reading, never upward.
            if (!force) CpuPowerCap.Reassert(mode, CpuPowerCap.TuningProfile());

            var firmware = CpuPowerLimits.ReadFirmware();
            var register = CpuPowerLimits.ReadRegister();

            if (firmware is null && register is null)
            {
                try
                {
                    await _dispatcher.InvokeAsync(() =>
                        Unavailable(
                            "PawnIO did not answer, so these limits cannot be read.",
                            "Check that the PawnIO driver is running; the log has the reason."));
                }
                catch (InvalidOperationException)
                {
                }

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

            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    var text = $"{mode} mode";

                    if (agree && register is { } same)
                    {
                        text += $" \u00b7 {same.Pl1Watts:0} W / {same.Pl2Watts:0} W";
                    }
                    else
                    {
                        if (firmware is { } asking)
                            text += $" \u00b7 asks {asking.Pl1Watts:0} W / {asking.Pl2Watts:0} W";
                        if (register is { } holding)
                            text += $" \u00b7 register {holding.Pl1Watts:0} W / {holding.Pl2Watts:0} W";
                    }

                    if (onBattery) text += " \u00b7 on battery";

                    _ui.Summary.Text = text;
                    _ui.Card.Visibility = Visibility.Visible;
                    _ui.Caption.Visibility = Visibility.Visible;

                    Populate(ceilings, writable, mode);
                });
            }
            catch (InvalidOperationException)
            {
                // The window closed while the read was in flight.
            }
        });
    }

    /// <summary>PL1 above PL2 is not a valid pair, so raising sustained pushes burst with it.</summary>
    public void OnSustainedChanged()
    {
        if (_updating) return;

        _ui.Burst.Minimum = _ui.Sustained.Value;
        UpdateLabels(_ceiling);
    }

    public void OnBurstChanged()
    {
        if (_updating) return;
        UpdateLabels(_ceiling);
    }

    public async Task ApplyAsync() => await ApplyCurrentAsync();

    /// <summary>
    /// Returns both limits to this mode's own values. The sliders land on the mode's request and
    /// that pair is applied like any other, so the register keeps following the mode.
    /// </summary>
    public async Task ResetAsync()
    {
        if (_updating || _ceiling is not { } mode) return;

        _updating = true;
        try
        {
            _ui.Sustained.Minimum = CpuPowerCap.FloorWatts;
            _ui.Sustained.Maximum = Math.Max(CpuPowerCap.FloorWatts, mode.Pl1);
            _ui.Sustained.Value = _ui.Sustained.Maximum;

            _ui.Burst.Minimum = _ui.Sustained.Value;
            _ui.Burst.Maximum = Math.Max(_ui.Sustained.Value, mode.Pl2);
            _ui.Burst.Value = _ui.Burst.Maximum;

            UpdateLabels(mode);
        }
        finally
        {
            _updating = false;
        }

        await ApplyCurrentAsync();
    }

    private async Task ApplyCurrentAsync()
    {
        if (_updating || _ceiling is null) return;

        var sustained = (int)Math.Round(_ui.Sustained.Value);
        var burst = (int)Math.Round(_ui.Burst.Value);

        SetEnabled(false);

        var result = await Task.Run(() => CpuPowerCap.Apply(_profile, sustained, burst));

        if (result.Ok && CpuPowerCap.Ceilings(_profile) is { } ceilings)
        {
            CpuPowerCap.SaveFor(_profile,
                sustained == ceilings.Pl1 ? 0 : sustained,
                burst == ceilings.Pl2 ? 0 : burst);
            SettingsManager.Save("CpuTuningProfile", (int)_profile);
        }

        if (_dispatcher.HasShutdownStarted) return;

        _message = result.Ok ? null : result.Message;
        _ui.Status.Text = result.Message;
        _ui.Status.Visibility = Visibility.Visible;

        // The register line changed with the write; rebuild it instead of leaving the old numbers.
        if (_key is { } key) Refresh(key.Mode, force: true);
        else SetEnabled(true);
    }

    private void Populate(CpuPowerCap.Limits? ceilings, bool writable, PowerProfile profile)
    {
        _profile = profile;
        _updating = true;

        try
        {
            if (ceilings is not { } mode)
            {
                _ceiling = null;
                SetEnabled(false);
                return;
            }

            _ceiling = mode;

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

            UpdateLabels(mode);

            SetEnabled(writable);

            _ui.Status.Text = !writable
                ? "The firmware has locked the power limit until the next reboot."
                : _message
                  ?? (applied.Pl1 == mode.Pl1 && applied.Pl2 == mode.Pl2
                      ? "Following this mode's own limits."
                      : $"Holding {applied.Pl1} W sustained / {applied.Pl2} W burst.");
            _ui.Status.Visibility = _ui.Status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }
    }

    private void UpdateLabels(CpuPowerCap.Limits? mode)
    {
        var sustained = (int)Math.Round(_ui.Sustained.Value);
        var burst = (int)Math.Round(_ui.Burst.Value);

        _ui.SustainedValue.Text = $"{sustained} W";
        _ui.BurstValue.Text = $"{burst} W";

        _ui.SustainedFloor.Text = $"{CpuPowerCap.FloorWatts} W";
        _ui.BurstFloor.Text = $"{sustained} W";

        // Only call the top "this mode" when it really is the mode's request.
        var top = (int)Math.Round(_ui.Sustained.Maximum);
        _ui.SustainedCeiling.Text = mode?.Pl1 == top ? $"{top} W \u00b7 this mode" : $"{top} W";
        _ui.BurstCeiling.Text = $"{Math.Round(_ui.Burst.Maximum)} W";
    }

    private void SetEnabled(bool enabled)
    {
        _ui.Sustained.IsEnabled = enabled;
        _ui.Burst.IsEnabled = enabled;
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

            _ceiling = null;
            SetEnabled(false);
            _ui.SustainedValue.Text = "-";
            _ui.BurstValue.Text = "-";

            // The headline goes on the status line so it reads before the explanation.
            _ui.Status.Text = text;
            _ui.Status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }
    }
}
