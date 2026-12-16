using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nitrous.Enums;
using Nitrous.Localization;
using Nitrous.Managers;

using ComboBox = System.Windows.Controls.ComboBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Nitrous.Ui;

/// <summary>
/// The Display card, shared by the compact dashboard and the desktop one: the monitor list, the
/// refresh-rate list and the summary label.
///
/// Each window owns its own controls and constructs one of these, so the two layouts cannot drift
/// apart. The rate belongs to the monitor on screen, so switching monitors keeps each display's own
/// choice; the summary always describes what is running, not what was chosen.
/// </summary>
internal sealed class DisplaySection
{
    public sealed record DisplayChoice(string Label, DisplayManager.DisplayTarget Target)
    {
        public string GdiName => Target.GdiName;

        // The ComboBox selection box renders ToString when only DisplayMemberPath is set.
        public override string ToString() => Label;
    }

    public sealed record RefreshChoice(string Label, int? Hz)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox _displays;
    private readonly ComboBox _rates;
    private readonly FrameworkElement _displayRow;
    private readonly TextBlock _summary;
    private bool _loading;

    public DisplaySection(ComboBox displays, ComboBox rates, FrameworkElement displayRow, TextBlock summary)
    {
        _displays = displays;
        _rates = rates;
        _displayRow = displayRow;
        _summary = summary;
    }

    /// <summary>The primary display's rate, for the profile sync's change check.</summary>
    public int LastSyncedHz { get; private set; }

    /// <summary>
    /// Fills the monitor list - shown only when more than one display is attached - then the rate
    /// dropdown with Auto and the rates that monitor declares.
    /// </summary>
    public void Sync()
    {
        _loading = true;

        var displays = DisplayManager.GetDisplays();
        var choices = new List<DisplayChoice>();

        for (var index = 0; index < displays.Count; index++)
        {
            var display = displays[index];
            var name = string.IsNullOrWhiteSpace(display.Monitor) ? Loc.F("Display {0}", index + 1) : display.Monitor;
            var label = display.IsPrimary ? Loc.F("{0} \u00b7 Primary", name) : name;
            choices.Add(new DisplayChoice(label, display));
        }

        // Keep the monitor the user is looking at across a re-sync; fall back to the primary, which
        // GetDisplays lists first.
        var remembered = (_displays.SelectedItem as DisplayChoice)?.GdiName
                         ?? SettingsManager.Get("RefreshDisplay", "");

        _displays.ItemsSource = choices;
        _displays.DisplayMemberPath = nameof(DisplayChoice.Label);

        var selected = choices.FirstOrDefault(c =>
                           string.Equals(c.GdiName, remembered, StringComparison.OrdinalIgnoreCase))
                       ?? choices.FirstOrDefault();

        _displayRow.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _displays.SelectedItem = selected;

        PopulateRates(selected);
        RefreshSummary();

        _loading = false;
    }

    public void OnDisplayChanged()
    {
        if (_loading || _displays.SelectedItem is not DisplayChoice choice)
            return;

        SettingsManager.Save("RefreshDisplay", choice.GdiName);

        _loading = true;
        PopulateRates(choice);
        _loading = false;

        RefreshSummary();
    }

    public void OnRateChanged()
    {
        if (_loading || _rates.SelectedItem is not RefreshChoice choice)
            return;

        var gdi = (_displays.SelectedItem as DisplayChoice)?.GdiName;

        if (choice.Hz is { } hz)
            DisplayManager.SetFixedRate(hz, gdi);
        else
            DisplayManager.SetAuto(gdi);

        RefreshSummary();
    }

    /// <summary>
    /// The selected monitor's own label: its EDID name and the rate it is running at, plus - for
    /// the built-in panel, the only path whose depth is read - the signal depth Windows reports:
    /// "27G64 @ 144 Hz \u00b7 10-bit".
    /// </summary>
    public void RefreshSummary()
    {
        var gdi = (_displays.SelectedItem as DisplayChoice)?.GdiName;
        var displays = DisplayManager.GetDisplays();

        var display = displays.FirstOrDefault(d =>
                          string.Equals(d.GdiName, gdi, StringComparison.OrdinalIgnoreCase))
                      ?? displays.FirstOrDefault();

        if (display is null)
        {
            _summary.Text = string.Empty;
            _summary.ToolTip = null;
            return;
        }

        var bits = display.IsPrimary ? DisplayManager.GetBitsPerColorChannel() : 0;
        var name = string.IsNullOrWhiteSpace(display.Monitor) ? display.Adapter : display.Monitor;

        var text = name;
        if (display.CurrentHz > 0)
            text = text.Length == 0 ? $"{display.CurrentHz} Hz" : $"{text} @ {display.CurrentHz} Hz";
        if (bits > 0)
            text = text.Length == 0 ? $"{bits}-bit" : $"{text} \u00b7 {bits}-bit";

        _summary.Text = text;
        _summary.ToolTip = text.Length > 0 ? text : null;

        // The profile sync compares the primary rate, because that is what Windows reports for the
        // default display; a secondary selection must not make that check fail every tick.
        LastSyncedHz = displays.FirstOrDefault(d => d.IsPrimary)?.CurrentHz ?? display.CurrentHz;
    }

    /// <summary>Auto and the rates one monitor declares at its current resolution.</summary>
    private void PopulateRates(DisplayChoice? display)
    {
        var choices = new List<RefreshChoice> { new(Loc.T("Auto"), null) };
        foreach (var hz in display?.Target.Rates ?? Array.Empty<int>())
            choices.Add(new RefreshChoice($"{hz} Hz", hz));

        _rates.ItemsSource = choices;
        _rates.DisplayMemberPath = nameof(RefreshChoice.Label);

        var gdi = display?.GdiName;
        var mode = DisplayManager.GetMode(gdi);
        var chosen = DisplayManager.GetChosenRefreshRate(gdi);

        var selected = choices[0];
        if (mode != RefreshMode.Auto)
        {
            foreach (var choice in choices)
            {
                if (choice.Hz == chosen)
                {
                    selected = choice;
                    break;
                }
            }
        }

        _rates.SelectedItem = selected;
    }
}
