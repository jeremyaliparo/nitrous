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

    /// <summary>The fixed parts of the editor: modes the machine has, its own refresh rates, the presets.</summary>
    private void BuildChoices()
    {
        SceneProfileBox.Items.Clear();
        foreach (var profile in AppProfileChoices())
            SceneProfileBox.Items.Add(new ComboBoxItem { Content = profile.ToString(), Tag = profile });

        SceneFanBox.Items.Clear();
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = AppFanMode.Leave });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = AppFanMode.Auto });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Max", Tag = AppFanMode.Max });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Custom (saved speeds)", Tag = AppFanMode.Custom });

        SceneRefreshBox.Items.Clear();
        SceneRefreshBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = -1 });
        SceneRefreshBox.Items.Add(new ComboBoxItem { Content = "Auto (follow the display)", Tag = 0 });
        foreach (var hz in DisplayManager.GetSupportedRefreshRates().OrderByDescending(hz => hz))
            SceneRefreshBox.Items.Add(new ComboBoxItem { Content = $"{hz} Hz", Tag = hz });

        SceneAudioBox.Items.Clear();
        SceneAudioBox.Items.Add(new ComboBoxItem { Content = "Leave the sound alone", Tag = "" });
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            SceneAudioBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
    }

    private static PowerProfile[] AppProfileChoices() =>
        AcerWmiManager.IsTurboModeSupported()
            ? [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Turbo]
            : [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance];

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
        SceneEditor.Visibility = Visibility.Visible;
        SceneEditorTitle.Text = _scenes.Any(saved => saved.Id == scene.Id)
            ? "Editing an existing scene"
            : "A new scene";
        SceneDeleteButton.Visibility = _scenes.Any(saved => saved.Id == scene.Id)
            ? Visibility.Visible
            : Visibility.Collapsed;

        SceneNameBox.Text = scene.Name;
        SelectTag(SceneProfileBox, scene.Profile);
        SelectTag(SceneFanBox, scene.SetFan ? scene.Fan : AppFanMode.Leave);
        SelectTag(SceneRefreshBox, scene.SetRefresh ? (scene.RefreshAuto ? 0 : scene.RefreshHz) : -1);
        SelectTag(SceneAudioBox, scene.SetAudio ? scene.Audio : "");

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

        var hz = TagOf<int>(SceneRefreshBox);
        _editing.SetRefresh = hz >= 0;
        _editing.RefreshAuto = hz <= 0;
        _editing.RefreshHz = Math.Max(0, hz);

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
