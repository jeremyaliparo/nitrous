using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nitrous.Diagnostics;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;

using ComboBox = System.Windows.Controls.ComboBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Nitrous.Ui;

/// <summary>
/// Acer TrueHarmony - the DTS APO4 preset - shared by both dashboards. The controller is COM and
/// can take a moment, so reads and writes run off the UI thread and the card only appears once DTS
/// answers with a real endpoint and presets.
///
/// DTS only processes its own endpoint, so when Windows is playing somewhere else the card says so
/// instead of letting a preset change look broken.
/// </summary>
internal sealed class SoundSection
{
    public sealed record SoundChoice(string Label, string Key)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox _preset;
    private readonly TextBlock _current;
    private readonly TextBlock _hint;
    private readonly Action<bool> _shown;
    private bool _loading;
    private bool _visible;
    private DtsTrueHarmony.State? _state;

    /// <param name="shown">Told whether the card has presets to show, so the host can hide its section.</param>
    public SoundSection(ComboBox preset, TextBlock current, TextBlock hint, Action<bool> shown)
    {
        _preset = preset;
        _current = current;
        _hint = hint;
        _shown = visible =>
        {
            _visible = visible;
            shown(visible);
        };
    }

    public void Initialize()
    {
        // Draw the last state DTS reported before asking the helper: the card is filled at once,
        // and the read below replaces it if anything changed.
        var cached = DtsTrueHarmony.ReadCached();
        if (cached is not null)
        {
            Apply(cached, null);
        }
        else if (SettingsManager.Get("DtsAvailable", -1) != 0)
        {
            // No cache yet on a machine that has not been proven absent: show the card in a
            // reading state so it does not appear late once DTS answers.
            BeginLoading();
            _shown(true);
        }
        else
        {
            _shown(false);
        }

        _ = Task.Run(() =>
        {
            var state = DtsTrueHarmony.Read();
            if (state is null)
            {
                // No controller here; remembered so the next launch does not show the card at all.
                SettingsManager.Save("DtsAvailable", 0);
                ShowLater(false);
                return;
            }

            SettingsManager.Save("DtsAvailable", 1);

            try
            {
                _preset.Dispatcher.BeginInvoke(new Action(() => Apply(state, null)));
            }
            catch (InvalidOperationException)
            {
                // The window went away between the read and the callback.
            }
        });
    }

    /// <summary>What the card says until DTS answers; the dropdown waits for real choices.</summary>
    private void BeginLoading()
    {
        _preset.IsEnabled = false;
        _preset.ItemsSource = null;
        _current.Text = Loc.T("Reading the audio controller\u2026");
        _current.ToolTip = null;
        _hint.Visibility = Visibility.Collapsed;
    }

    private void ShowLater(bool shown)
    {
        try
        {
            _preset.Dispatcher.BeginInvoke(new Action(() => _shown(shown)));
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// The preset follows the audio jack, so re-read on activation and after a change - but only while
    /// the card is shown. Each read starts a helper process, and a machine without DTS would otherwise
    /// launch one on every activation; the compact window guards its refresh the same way.
    /// </summary>
    public void Refresh()
    {
        if (!_visible) return;

        _ = Task.Run(() =>
        {
            var state = DtsTrueHarmony.Read();
            if (state is null) return;

            try
            {
                _preset.Dispatcher.BeginInvoke(new Action(() =>
                {
                    // A change in flight owns the dropdown; its read-back will land next.
                    if (!_loading) Apply(state, null);
                }));
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    /// <summary>Applies the dropdown's choice; the window calls this from its SelectionChanged.</summary>
    public async void OnPresetChanged()
    {
        if (_loading || _preset.SelectedItem is not SoundChoice choice)
            return;

        _loading = true;
        try
        {
            var (applied, message) = await Task.Run(() => DtsTrueHarmony.Set(choice.Key));

            if (applied is not null)
            {
                Logger.Info($"TrueHarmony: {message}");
                Apply(applied, null);

                // A rule that owns the sound must see a manual change as the new restore target.
                AppProfileChangeSignal.Notify();
            }
            else
            {
                Logger.Warn($"TrueHarmony: {message}");

                // Put the dropdown back on what DTS is actually running.
                if (_state is not null) Apply(_state, message);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("TrueHarmony: preset change failed.", ex);
            if (_state is not null) Apply(_state, Loc.T("Preset change failed."));
        }
        finally
        {
            _loading = false;
        }
    }

    private void Apply(DtsTrueHarmony.State state, string? message)
    {
        _state = state;

        var choices = state.Bases
            .Select(key => new SoundChoice(Loc.T(DtsTrueHarmony.LabelFor(key)), key))
            .ToList();

        // DTS can report a mode the endpoint no longer lists (an older preset); show it rather than
        // leaving the dropdown blank.
        if (!choices.Any(c => string.Equals(c.Key, state.CurrentBase, StringComparison.OrdinalIgnoreCase)))
            choices.Insert(0, new SoundChoice(Loc.T(DtsTrueHarmony.LabelFor(state.CurrentBase)), state.CurrentBase));

        _loading = true;
        _preset.IsEnabled = true;
        _preset.ItemsSource = choices;
        _preset.DisplayMemberPath = nameof(SoundChoice.Label);
        _preset.SelectedItem = choices.FirstOrDefault(c =>
            string.Equals(c.Key, state.CurrentBase, StringComparison.OrdinalIgnoreCase));
        _loading = false;

        _current.Text = message ?? Loc.T(DtsTrueHarmony.OutputLabel(state.OutputSuffix));
        _current.ToolTip = $"{state.FriendlyName} \u00b7 {state.OutputSuffix}";

        var offEndpoint = !state.IsDefaultEndpoint && !string.IsNullOrWhiteSpace(state.DefaultEndpoint);
        _hint.Text = offEndpoint
            ? Loc.F("TrueHarmony only affects the {0}. Windows is playing on {1}.",
                Loc.T(DtsTrueHarmony.OutputLabel(state.OutputSuffix)), state.DefaultEndpoint)
            : string.Empty;
        _hint.Visibility = offEndpoint ? Visibility.Visible : Visibility.Collapsed;

        _shown(choices.Count > 0);
    }
}
