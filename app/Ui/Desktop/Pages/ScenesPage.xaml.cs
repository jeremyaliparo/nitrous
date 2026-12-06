using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Ui.Controls;

using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using UserControl = System.Windows.Controls.UserControl;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace Nitrous.Ui.Desktop.Pages;

/// <summary>
/// The SCENES page: the saved bundles as cards, and one editor. Applying a scene writes its id; the
/// tray applies the bundle, so the click is the same whichever dashboard is open.
/// </summary>
public partial class ScenesPage : UserControl
{
    private List<Scene> _scenes = new();
    private Scene? _editing;
    private bool _loading;
    private List<(int Value, string Label)> _boostChoices = new();

    public ScenesPage()
    {
        InitializeComponent();
        BuildChoices();
    }

    internal void OnShown() => Reload();

    /// <summary>The offscreen capture opens the editor on the first scene, for the site shot.</summary>
    internal void ShowEditorForCapture()
    {
        Reload();
        OpenEditor(_scenes.FirstOrDefault() ?? new Scene { Name = "Gaming" });
    }

    private void Reload()
    {
        _scenes = SceneStore.Load();
        BuildCards();
    }

    /// <summary>The fixed parts of the editor: modes the machine has, the CPU knob it has, the presets.</summary>
    private void BuildChoices()
    {
        SceneProfileBox.Items.Clear();
        foreach (var profile in ProfileChoices())
            SceneProfileBox.Items.Add(new ComboBoxItem { Content = profile.ToString(), Tag = profile });
        SceneProfileBox.SelectionChanged += (_, _) =>
        {
            if (!_loading) UpdateCpuLimits();
        };

        SceneFanBox.Items.Clear();
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = AppFanMode.Leave });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = AppFanMode.Auto });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Max", Tag = AppFanMode.Max });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Custom (saved speeds)", Tag = AppFanMode.Custom });

        // An Intel board carries package power limits; elsewhere the CPU part is processor boost,
        // because the min/max state already belongs to the power mode.
        _boostChoices = PawnIo.HasIntelCpu ? new() : BoostChoices();

        SceneCpuBoostRow.Visibility = !PawnIo.HasIntelCpu && _boostChoices.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        SceneCpuLimitsRow.Visibility = PawnIo.HasIntelCpu ? Visibility.Visible : Visibility.Collapsed;

        SceneCpuBoostBox.Items.Clear();
        SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = -1 });
        foreach (var (value, label) in _boostChoices)
            SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });

        var gpuReady = NvidiaGpuManager.IsClockManagementEnabled();
        SceneGpuToggle.IsEnabled = gpuReady;
        SceneGpuNote.Visibility = gpuReady ? Visibility.Collapsed : Visibility.Visible;

        SceneAudioBox.Items.Clear();
        SceneAudioBox.Items.Add(new ComboBoxItem { Content = "Leave the sound alone", Tag = "" });
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            SceneAudioBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
    }

    private static PowerProfile[] ProfileChoices() =>
        AcerWmiManager.IsTurboModeSupported()
            ? [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Turbo]
            : [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance];

    /// <summary>Boost modes a scene may set: off and aggressive, from the values Windows reported.</summary>
    private static List<(int Value, string Label)> BoostChoices()
    {
        var choices = new List<(int Value, string Label)>();
        var snapshot = CpuPowerManager.GetBoostModeSnapshot();

        foreach (var (name, label) in new[] { ("Disabled", "Disabled"), ("Aggressive", "Aggressive") })
        {
            var option = snapshot.Options.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));

            // The documented fallback list puts Disabled at 0 and Aggressive at 2.
            choices.Add((option?.Value ?? (name == "Disabled" ? 0 : 2), label));
        }

        return choices;
    }

    private void UpdateCpuLimits()
    {
        if (!PawnIo.HasIntelCpu) return;

        var ceilings = CpuPowerCap.Ceilings(TagOf<PowerProfile>(SceneProfileBox));

        SceneCpuLimitsToggle.IsEnabled = ceilings is not null;
        if (ceilings is not { } mode)
        {
            SceneCpuLimitsToggle.IsChecked = false;
            SceneCpuLimitsFields.Visibility = Visibility.Collapsed;
            return;
        }

        _loading = true;
        try
        {
            ScenePl1Slider.Minimum = CpuPowerCap.FloorWatts;
            ScenePl1Slider.Maximum = Math.Max(CpuPowerCap.FloorWatts + 1, mode.Pl1);
            ScenePl2Slider.Minimum = CpuPowerCap.FloorWatts;
            ScenePl2Slider.Maximum = Math.Max(mode.Pl1 + 1, mode.Pl2);
        }
        finally
        {
            _loading = false;
        }
    }

    private void SceneCpuLimits_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var on = SceneCpuLimitsToggle.IsChecked == true;
        SceneCpuLimitsFields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

        if (on && ScenePl1Slider.Value <= ScenePl1Slider.Minimum &&
            CpuPowerCap.Ceilings(TagOf<PowerProfile>(SceneProfileBox)) is { } mode)
        {
            _loading = true;
            try
            {
                ScenePl1Slider.Value = Math.Min(mode.Pl1, ScenePl1Slider.Maximum);
                ScenePl2Slider.Value = Math.Min(mode.Pl2, ScenePl2Slider.Maximum);
            }
            finally
            {
                _loading = false;
            }
        }

        UpdateSliderLabels();
    }

    private void SceneGpu_Changed(object sender, RoutedEventArgs e) =>
        SceneGpuFields.Visibility = SceneGpuToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private void ScenePl1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void ScenePl2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void SceneGpuCore_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void SceneGpuMemory_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void UpdateSliderLabels()
    {
        // The sliders raise ValueChanged while the page is still being parsed.
        if (ScenePl1Text is null || ScenePl2Text is null || SceneGpuCoreText is null || SceneGpuMemoryText is null) return;

        ScenePl1Text.Text = $"{(int)Math.Round(ScenePl1Slider.Value)} W";
        ScenePl2Text.Text = $"{(int)Math.Round(ScenePl2Slider.Value)} W";
        SceneGpuCoreText.Text = $"+{(int)Math.Round(SceneGpuCoreSlider.Value)} MHz";
        SceneGpuMemoryText.Text = $"+{(int)Math.Round(SceneGpuMemorySlider.Value)} MHz";
    }

    private void BuildCards()
    {
        SceneCards.Children.Clear();
        var active = SceneStore.ActiveId;
        ScenesEmptyText.Visibility = _scenes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var scene in _scenes)
        {
            var body = new StackPanel();

            body.Children.Add(new TextBlock
            {
                Text = scene.Name.ToUpperInvariant(),
                FontFamily = (FontFamily)FindResource("UiFontFamily"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource(scene.Id == active ? "AccentBrush" : "TextPrimaryBrush")
            });

            body.Children.Add(new TextBlock
            {
                Text = scene.Summary,
                Margin = new Thickness(0, 5, 0, 0),
                FontSize = 9,
                LineHeight = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("TextDimBrush")
            });

            if (scene.Id == active)
            {
                body.Children.Add(new TextBlock
                {
                    Text = "ACTIVE",
                    Margin = new Thickness(0, 7, 0, 0),
                    FontFamily = (FontFamily)FindResource("UiFontFamily"),
                    FontSize = 8,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("AccentBrush")
                });
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

            var apply = new Button
            {
                Content = scene.Id == active ? "Applied" : "Apply",
                Style = (Style)FindResource("SmallButton"),
                IsEnabled = scene.Id != active
            };
            apply.Click += (_, _) =>
            {
                SceneStore.SetActive(scene.Id);
                Reload();
            };
            buttons.Children.Add(apply);

            var edit = new Button { Content = "Edit", Style = (Style)FindResource("SmallButton"), Margin = new Thickness(6, 0, 0, 0) };
            edit.Click += (_, _) => OpenEditor(scene);
            buttons.Children.Add(edit);

            body.Children.Add(buttons);

            SceneCards.Children.Add(new ChamferedBorder
            {
                Style = (Style)FindResource("DashPanel"),
                Width = 260,
                Margin = new Thickness(0, 0, 10, 10),
                Child = body
            });
        }
    }

    private void NewScene_Click(object sender, RoutedEventArgs e) =>
        OpenEditor(new Scene { Name = NextName() });

    private string NextName()
    {
        for (var i = 1; i < 50; i++)
        {
            var candidate = $"Scene {i}";
            if (_scenes.All(scene => !string.Equals(scene.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return "Scene";
    }

    private void OpenEditor(Scene scene)
    {
        _editing = scene;
        var saved = _scenes.Any(candidate => candidate.Id == scene.Id);

        SceneEditor.Visibility = Visibility.Visible;
        SceneEditorTitle.Text = saved ? "Editing an existing scene" : "A new scene";
        SceneDeleteButton.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;

        _loading = true;
        try
        {
            SceneNameBox.Text = scene.Name;
            SelectTag(SceneProfileBox, scene.Profile);
            SelectTag(SceneFanBox, scene.SetFan ? scene.Fan : AppFanMode.Leave);
            SelectTag(SceneCpuBoostBox, scene.SetCpu ? scene.CpuBoost : -1);
            SelectTag(SceneAudioBox, scene.SetAudio ? scene.Audio : "");

            SceneGpuToggle.IsChecked = scene.SetGpu;
            SceneGpuCoreSlider.Value = scene.GpuCore;
            SceneGpuMemorySlider.Value = scene.GpuMemory;

            SceneCpuLimitsToggle.IsChecked = scene.SetCpu && PawnIo.HasIntelCpu;
            ScenePl1Slider.Value = scene.CpuPl1 > 0 ? scene.CpuPl1 : ScenePl1Slider.Minimum;
            ScenePl2Slider.Value = scene.CpuPl2 > 0 ? scene.CpuPl2 : ScenePl2Slider.Minimum;

            UpdateCpuLimits();
        }
        finally
        {
            _loading = false;
        }

        SceneGpuFields.Visibility = scene.SetGpu ? Visibility.Visible : Visibility.Collapsed;
        SceneCpuLimitsFields.Visibility = SceneCpuLimitsToggle.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateSliderLabels();

        SceneNameBox.Focus();
        SceneNameBox.SelectAll();
    }

    private static void SelectTag(ComboBox box, object? tag)
    {
        box.SelectedIndex = -1;
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if (Equals(item.Tag, tag))
            {
                box.SelectedItem = item;
                return;
            }
        }

        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static T? TagOf<T>(ComboBox box)
    {
        if (box.SelectedItem is ComboBoxItem item && item.Tag is T value) return value;
        return default;
    }

    private void SaveScene_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;

        var name = (SceneNameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            SceneEditorTitle.Text = "A scene needs a name";
            SceneNameBox.Focus();
            return;
        }

        if (_scenes.Any(scene => scene.Id != _editing.Id &&
                                 string.Equals(scene.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            SceneEditorTitle.Text = "That name is already taken";
            SceneNameBox.Focus();
            return;
        }

        _editing.Name = name;
        _editing.SetProfile = true;
        _editing.Profile = TagOf<PowerProfile>(SceneProfileBox);

        _editing.Fan = TagOf<AppFanMode>(SceneFanBox);
        _editing.SetFan = _editing.Fan != AppFanMode.Leave;

        if (PawnIo.HasIntelCpu)
        {
            var on = SceneCpuLimitsToggle.IsChecked == true;
            var pl2 = (int)Math.Round(ScenePl2Slider.Value);
            var pl1 = Math.Min((int)Math.Round(ScenePl1Slider.Value), pl2);

            _editing.SetCpu = on;
            _editing.CpuBoost = -1;
            _editing.CpuPl1 = on ? pl1 : 0;
            _editing.CpuPl2 = on ? pl2 : 0;
        }
        else
        {
            var boost = TagOf<int>(SceneCpuBoostBox);
            _editing.SetCpu = boost >= 0;
            _editing.CpuBoost = boost;
            _editing.CpuPl1 = 0;
            _editing.CpuPl2 = 0;
        }

        var gpuOn = SceneGpuToggle.IsChecked == true && NvidiaGpuManager.IsClockManagementEnabled();
        _editing.SetGpu = gpuOn;
        _editing.GpuCore = gpuOn ? (int)Math.Round(SceneGpuCoreSlider.Value) : 0;
        _editing.GpuMemory = gpuOn ? (int)Math.Round(SceneGpuMemorySlider.Value) : 0;

        var audio = TagOf<string>(SceneAudioBox) ?? "";
        _editing.SetAudio = audio.Length > 0;
        _editing.Audio = audio;

        if (_scenes.All(scene => scene.Id != _editing.Id))
            _scenes.Add(_editing);

        SceneStore.Save(_scenes);
        SceneEditor.Visibility = Visibility.Collapsed;
        _editing = null;
        Reload();
    }

    private void CancelScene_Click(object sender, RoutedEventArgs e)
    {
        SceneEditor.Visibility = Visibility.Collapsed;
        _editing = null;
    }

    private void DeleteScene_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;

        var answer = MessageBox.Show(
            $"Delete the scene \"{_editing.Name}\"?",
            "Scenes", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _scenes.RemoveAll(scene => scene.Id == _editing.Id);
        SceneStore.Save(_scenes);
        SceneEditor.Visibility = Visibility.Collapsed;
        _editing = null;
        Reload();
    }
}
