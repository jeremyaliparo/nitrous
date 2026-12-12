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
public sealed partial class ScenesPage : UserControl
{
    private List<Scene> _scenes = new();
    private Scene? _editing;
    private bool _loading;
    private List<CpuPowerManager.BoostModeOption> _boostModes = new();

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

    /// <summary>The fixed parts of the editor: modes the machine has, its boost options, the presets.</summary>
    private void BuildChoices()
    {
        SceneProfileBox.Items.Clear();
        foreach (var profile in ProfileChoices())
            SceneProfileBox.Items.Add(new ComboBoxItem { Content = profile.ToString(), Tag = profile });
        SceneProfileBox.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            UpdateCpuLimits();
            UpdateFanLock();
            UpdateTuningNotes();
        };

        SceneFanBox.Items.Clear();
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = AppFanMode.Leave });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = AppFanMode.Auto });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Max", Tag = AppFanMode.Max });
        SceneFanBox.Items.Add(new ComboBoxItem { Content = "Custom (saved speeds)", Tag = AppFanMode.Custom });

        // CoolBoost exists only where the firmware function is CoolBoost.
        SceneCoolBoostBox.Items.Clear();
        SceneCoolBoostBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = -1 });
        SceneCoolBoostBox.Items.Add(new ComboBoxItem { Content = "On", Tag = 1 });
        SceneCoolBoostBox.Items.Add(new ComboBoxItem { Content = "Off", Tag = 0 });
        SceneCoolBoostRow.Visibility = AcerWmiManager.CoolBoostSupported
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Boost is offered on every board; package power limits on Intel MSR or mapped AMD SMU.
        SceneCpuBoostBox.Items.Clear();
        SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = -1 });

        SceneCpuLimitsFields.Visibility = PawnIo.HasSupportedCpu ? Visibility.Visible : Visibility.Collapsed;
        SceneCpuToggle.IsEnabled = PawnIo.HasSupportedCpu;
        SceneCpuToggle.ToolTip = PawnIo.HasAmdCpu
            ? "Set processor boost and AMD SMU package power / current limits."
            : "Set processor boost and, on an Intel board, the package power limits.";

        LoadBoostModesAsync();

        var gpuReady = NvidiaGpuManager.IsClockManagementEnabled();
        SceneGpuToggle.IsEnabled = gpuReady;
        SceneGpuNote.Visibility = gpuReady ? Visibility.Collapsed : Visibility.Visible;

        SceneAudioBox.Items.Clear();
        SceneAudioBox.Items.Add(new ComboBoxItem { Content = "Leave the sound alone", Tag = "" });
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            SceneAudioBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
    }

    private static PowerProfile[] ProfileChoices() => AcerWmiManager.SupportedProfileChoices().ToArray();

    /// <summary>
    /// Quiet and Eco keep the fans on Auto, so a scene in one of those modes cannot set them. The
    /// box shows the value the tray will apply and stops taking input, rather than accepting Max and
    /// silently discarding it when the scene runs.
    /// </summary>
    private void UpdateFanLock()
    {
        var locked = AcerWmiManager.FansLockedForMode(TagOf<PowerProfile>(SceneProfileBox));

        SceneFanBox.IsEnabled = !locked;
        SceneFanLockNote.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        SceneFanNote.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;

        if (!locked) return;

        _loading = true;
        try
        {
            SelectTag(SceneFanBox, AppFanMode.Auto);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>
    /// The package limits belong to a mode, so their sliders are bounded by that mode's ceilings. The
    /// ceilings only exist once the machine has switched into the mode at least once (or on AMD,
    /// after a live SMU table read).
    /// </summary>
    private void UpdateCpuLimits()
    {
        if (!PawnIo.HasSupportedCpu) return;

        var profile = TagOf<PowerProfile>(SceneProfileBox);

        if (PawnIo.HasAmdCpu)
        {
            var requestId = ++_cpuLimitsRequestId;
            var cached = CpuPowerCap.AmdCeilingsCached(profile);
            if (cached is not null)
            {
                ApplyAmdCpuLimits(cached.Value);
                return;
            }

            SceneCpuLimitsFields.IsEnabled = false;
            SceneCpuLimitsFields.Visibility = Visibility.Collapsed;

            _ = Task.Run(() =>
            {
                var fetched = CpuPowerCap.AmdCeilings(profile);
                try
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (requestId != _cpuLimitsRequestId) return;
                        if (fetched is not { FastWatts: > 0 } mode)
                        {
                            SceneCpuLimitsFields.IsEnabled = false;
                            SceneCpuLimitsFields.Visibility = Visibility.Collapsed;
                            return;
                        }

                        ApplyAmdCpuLimits(mode);
                    });
                }
                catch (InvalidOperationException) { }
            });
            return;
        }

        var ceilings = CpuPowerCap.Ceilings(profile);

        SceneCpuLimitsFields.IsEnabled = ceilings is not null;
        if (ceilings is not { } intelMode)
        {
            SceneCpuLimitsFields.Visibility = Visibility.Collapsed;
            return;
        }

        SceneCpuLimitsFields.Visibility = Visibility.Visible;
        ScenePl1Label.Text = "Sustained (PL1)";
        ScenePl2Label.Text = "Burst (PL2)";
        ScenePl2Row.Visibility = Visibility.Visible;
        SceneTdcRow.Visibility = Visibility.Collapsed;

        _loading = true;
        try
        {
            ScenePl1Slider.Minimum = CpuPowerCap.FloorWatts;
            ScenePl1Slider.Maximum = Math.Max(CpuPowerCap.FloorWatts + 1, intelMode.Pl1);
            ScenePl2Slider.Minimum = CpuPowerCap.FloorWatts;
            ScenePl2Slider.Maximum = Math.Max(intelMode.Pl1 + 1, intelMode.Pl2);
        }
        finally
        {
            _loading = false;
        }
    }

    private void ApplyAmdCpuLimits(CpuPowerCap.AmdCeiling mode)
    {
        SceneCpuLimitsFields.IsEnabled = true;
        SceneCpuLimitsFields.Visibility = Visibility.Visible;
        ScenePl1Label.Text = "Package power (PPT)";
        ScenePl2Label.Text = "Peak current (EDC)";

        _loading = true;
        try
        {
            var minPpt = Math.Min(CpuPowerCap.FloorWatts, mode.FastWatts);
            ScenePl1Slider.Minimum = minPpt;
            ScenePl1Slider.Maximum = Math.Max(minPpt, mode.FastWatts);
            ScenePl1Slider.Value = _editing is { CpuPl1: > 0 } e1
                ? Math.Clamp(e1.CpuPl1, ScenePl1Slider.Minimum, ScenePl1Slider.Maximum)
                : ScenePl1Slider.Maximum;

            if (mode.EdcAmps > 0)
            {
                ScenePl2Row.Visibility = Visibility.Visible;
                var minEdc = Math.Min(CpuPowerCap.FloorAmps, mode.EdcAmps);
                ScenePl2Slider.Minimum = minEdc;
                ScenePl2Slider.Maximum = Math.Max(minEdc, mode.EdcAmps);
                ScenePl2Slider.Value = _editing is { CpuPl2: > 0 } e2
                    ? Math.Clamp(e2.CpuPl2, ScenePl2Slider.Minimum, ScenePl2Slider.Maximum)
                    : ScenePl2Slider.Maximum;
            }
            else
            {
                ScenePl2Row.Visibility = Visibility.Collapsed;
            }

            if (mode.TdcAmps > 0)
            {
                SceneTdcRow.Visibility = Visibility.Visible;
                var minTdc = Math.Min(CpuPowerCap.FloorAmps, mode.TdcAmps);
                SceneTdcSlider.Minimum = minTdc;
                SceneTdcSlider.Maximum = Math.Max(minTdc, mode.TdcAmps);
                SceneTdcSlider.Value = _editing is { CpuTdc: > 0 } e3
                    ? Math.Clamp(e3.CpuTdc, SceneTdcSlider.Minimum, SceneTdcSlider.Maximum)
                    : SceneTdcSlider.Maximum;
            }
            else
            {
                SceneTdcRow.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _loading = false;
        }

        UpdateSliderLabels();
    }

    private void SceneCpu_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var on = SceneCpuToggle.IsChecked == true;
        SceneCpuFields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        UpdateCpuLimits();
        UpdateSliderLabels();
        UpdateTuningNotes();
    }

    private void SceneGpu_Changed(object sender, RoutedEventArgs e)
    {
        var on = SceneGpuToggle.IsChecked == true;
        SceneGpuFields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

        if (on) UpdateGpuBounds();
        UpdateTuningNotes();
    }

    private void UpdateTuningNotes()
    {
        var profile = TagOf<PowerProfile>(SceneProfileBox);
        SceneCpuInherit.Text = SceneTuningText.CpuNote(profile, SceneCpuToggle.IsChecked == true);
        SceneGpuInherit.Text = SceneTuningText.GpuNote(profile, SceneGpuToggle.IsChecked == true);
    }

    private void SceneAdvanced_Changed(object sender, RoutedEventArgs e) =>
        SceneAdvancedFields.Visibility = SceneAdvancedToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private void LoadBoostModesAsync()
    {
        _ = Task.Run(() =>
        {
            var options = CpuPowerManager.GetBoostModeSnapshot().Options.ToList();
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    _boostModes = options;
                    var previousLoading = _loading;
                    _loading = true;
                    try
                    {
                        var selectedTag = TagOf<int>(SceneCpuBoostBox);
                        SceneCpuBoostBox.Items.Clear();
                        SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = "Leave unchanged", Tag = -1 });
                        foreach (var mode in _boostModes)
                            SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = mode.Name, Tag = mode.Value });

                        SelectTag(SceneCpuBoostBox, _editing is not null ? _editing.CpuBoost : selectedTag);

                        var cpuAvailable = _boostModes.Count > 0 || PawnIo.HasSupportedCpu;
                        SceneCpuToggle.IsEnabled = cpuAvailable;
                        SceneCpuToggle.ToolTip = cpuAvailable
                            ? (PawnIo.HasAmdCpu
                                ? "Set processor boost and AMD SMU package power / current limits."
                                : "Set processor boost and, on an Intel board, the package power limits.")
                            : "This machine exposes no processor boost modes.";
                    }
                    finally
                    {
                        _loading = previousLoading;
                    }
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    /// <summary>
    /// The thermal target and the clock cap are bounded by what the driver reports, and both reads
    /// return null rather than waking a sleeping GPU.
    /// </summary>
    private void UpdateGpuBounds()
    {
        var requestId = ++_gpuBoundsRequestId;
        _loading = true;
        try
        {
            SceneGpuCoreSlider.Minimum = NvidiaGpuManager.MinCoreOffset;
            SceneGpuMemorySlider.Minimum = NvidiaGpuManager.MinMemoryOffset;

            if (GpuPowerState.IsAsleep)
            {
                SceneGpuThermalSlider.IsEnabled = false;
                _sceneGpuClockStock = 0;
                SceneGpuClockSlider.IsEnabled = false;
                return;
            }
        }
        finally
        {
            _loading = false;
        }

        UpdateSliderLabels();

        _ = Task.Run(() =>
        {
            var thermal = GpuThermalTarget.Read();
            var maxClock = GpuClockLimit.MaximumMhz();
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (requestId != _gpuBoundsRequestId) return;

                    _loading = true;
                    try
                    {
                        if (thermal is { } t)
                        {
                            SceneGpuThermalSlider.Minimum = t.Min;
                            SceneGpuThermalSlider.Maximum = t.Default;
                            SceneGpuThermalSlider.IsEnabled = true;
                            if (!_gpuThermalTouched && _editing is not null)
                                SceneGpuThermalSlider.Value = _editing.GpuThermal > 0 ? _editing.GpuThermal : SceneGpuThermalSlider.Maximum;
                        }
                        else
                        {
                            SceneGpuThermalSlider.IsEnabled = false;
                        }

                        if (maxClock is { } clock)
                        {
                            _sceneGpuClockStock = clock;
                            SceneGpuClockSlider.Minimum = GpuClockLimit.FloorMhz;
                            SceneGpuClockSlider.Maximum = SceneClockCeiling();
                            SceneGpuClockSlider.IsEnabled = true;
                            if (!_gpuClockTouched && _editing is not null)
                                SceneGpuClockSlider.Value = _editing.GpuClock > 0 ? _editing.GpuClock : SceneGpuClockSlider.Maximum;
                        }
                        else
                        {
                            _sceneGpuClockStock = 0;
                            SceneGpuClockSlider.IsEnabled = false;
                        }
                    }
                    finally
                    {
                        _loading = false;
                    }

                    UpdateSliderLabels();
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    private void ScenePl1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void ScenePl2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void SceneTdc_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private int _sceneGpuClockStock;
    private int _gpuBoundsRequestId;
    private int _cpuLimitsRequestId;
    private bool _gpuThermalTouched;
    private bool _gpuClockTouched;

    private void SceneGpuCore_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // The cap's top follows the scene's core offset, the same way the GPU card does.
        if (_sceneGpuClockStock > 0)
            SceneGpuClockSlider.Maximum = SceneClockCeiling();

        UpdateSliderLabels();
    }

    /// <summary>The cap's top in the editor: the driver's maximum plus the scene's core offset.</summary>
    private double SceneClockCeiling() =>
        _sceneGpuClockStock > 0
            ? GpuClockLimit.CeilingFor(_sceneGpuClockStock, (int)Math.Round(SceneGpuCoreSlider.Value))
            : SceneGpuClockSlider.Maximum;

    private void SceneGpuMemory_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void SceneGpuThermal_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading) _gpuThermalTouched = true;
        UpdateSliderLabels();
    }

    private void SceneGpuClock_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading) _gpuClockTouched = true;
        UpdateSliderLabels();
    }

    private void UpdateSliderLabels()
    {
        // The sliders raise ValueChanged while the page is still being parsed.
        if (ScenePl1Text is null || ScenePl2Text is null || SceneTdcText is null ||
            SceneGpuCoreText is null || SceneGpuMemoryText is null ||
            SceneGpuThermalText is null || SceneGpuClockText is null)
            return;

        if (PawnIo.HasAmdCpu)
        {
            ScenePl1Text.Text = $"{(int)Math.Round(ScenePl1Slider.Value)} W";
            ScenePl2Text.Text = $"{(int)Math.Round(ScenePl2Slider.Value)} A";
            SceneTdcText.Text = $"{(int)Math.Round(SceneTdcSlider.Value)} A";
        }
        else
        {
            ScenePl1Text.Text = $"{(int)Math.Round(ScenePl1Slider.Value)} W";
            ScenePl2Text.Text = $"{(int)Math.Round(ScenePl2Slider.Value)} W";
        }
        SceneGpuCoreText.Text = $"{NvidiaGpuManager.FormatOffset((int)Math.Round(SceneGpuCoreSlider.Value))} MHz";
        SceneGpuMemoryText.Text = $"{NvidiaGpuManager.FormatOffset((int)Math.Round(SceneGpuMemorySlider.Value))} MHz";
        SceneGpuThermalText.Text = AtSliderMaximum(SceneGpuThermalSlider)
            ? "Default"
            : $"{(int)Math.Round(SceneGpuThermalSlider.Value)} °C";
        SceneGpuClockText.Text = AtSliderMaximum(SceneGpuClockSlider)
            ? "No cap"
            : $"{(int)Math.Round(SceneGpuClockSlider.Value)} MHz";
    }

    /// <summary>The top of a bounded range means "leave it to the driver", which is stored as zero.</summary>
    private static bool AtSliderMaximum(Slider slider) =>
        Math.Abs(slider.Value - slider.Maximum) < 0.5;

    private void BuildCards()
    {
        SceneCards.Children.Clear();
        var active = SceneStore.ActiveId;
        ScenesEmptyText.Visibility = _scenes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var scene in _scenes)
        {
            var body = new StackPanel();

            // The card-title language every other page uses: accent bar, tracked name, and an accent
            // wash badge for the one that is running.
            var title = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            title.Children.Add(new Border
            {
                Width = 3,
                Height = 11,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)FindResource("AccentBrush")
            });

            title.Children.Add(new TextBlock
            {
                Text = scene.Name.ToUpperInvariant(),
                FontFamily = (FontFamily)FindResource("UiFontFamily"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 168,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource(scene.Id == active ? "AccentBrush" : "TextPrimaryBrush")
            });

            var titleRow = new Grid();
            titleRow.Children.Add(title);

            if (scene.Id == active)
            {
                var badge = new Border
                {
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Height = 18,
                    Padding = new Thickness(6, 0, 6, 0),
                    BorderThickness = new Thickness(1),
                    Background = (Brush)FindResource("AccentSoftBrush"),
                    BorderBrush = (Brush)FindResource("AccentBrush")
                };

                badge.Child = new TextBlock
                {
                    Text = "ACTIVE",
                    FontFamily = (FontFamily)FindResource("UiFontFamily"),
                    FontSize = 7.5,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("AccentBrush")
                };

                titleRow.Children.Add(badge);
            }

            body.Children.Add(titleRow);

            body.Children.Add(new TextBlock
            {
                Text = scene.Summary,
                Margin = new Thickness(0, 6, 0, 0),
                FontSize = 9,
                LineHeight = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("TextDimBrush")
            });

            if (scene.Description.Length > 0)
            {
                body.Children.Add(new TextBlock
                {
                    Text = scene.Description,
                    Margin = new Thickness(0, 4, 0, 0),
                    FontSize = 8.5,
                    LineHeight = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)FindResource("TextMutedBrush")
                });
            }

            var footerDivider = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 10, 0, 8),
                Background = (Brush)FindResource("LineBrush")
            };
            body.Children.Add(footerDivider);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };

            var apply = new Button
            {
                Content = scene.Id == active ? "Applied" : "Apply",
                Style = (Style)FindResource(scene.Id == active ? "SmallButton" : "AccentButton"),
                Height = 22,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 8,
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

            var card = new ChamferedBorder
            {
                Style = (Style)FindResource("DashPanel"),
                Width = 280,
                Margin = new Thickness(0, 0, 10, 10),
                Child = body
            };

            // The running scene keeps an accent edge, so it reads at a glance without opening a card.
            if (scene.Id == active)
            {
                card.IsActive = true;
                card.SetResourceReference(ChamferedBorder.ActiveBrushProperty, "AccentBrush");
            }

            SceneCards.Children.Add(card);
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
        _gpuThermalTouched = false;
        _gpuClockTouched = false;
        var saved = _scenes.Any(candidate => candidate.Id == scene.Id);

        SceneEditor.Visibility = Visibility.Visible;
        SceneEditorTitle.Text = saved ? "Editing an existing scene" : "A new scene";
        SceneDeleteButton.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;

        _loading = true;
        try
        {
            SceneNameBox.Text = scene.Name;
            SceneDescriptionBox.Text = scene.Description;
            SelectTag(SceneProfileBox, scene.Profile);
            SelectTag(SceneFanBox, scene.SetFan ? scene.Fan : AppFanMode.Leave);
            SelectTag(SceneCoolBoostBox, scene.SetCoolBoost ? (scene.CoolBoostOn ? 1 : 0) : -1);
            SelectTag(SceneCpuBoostBox, scene.CpuBoost);
            SelectTag(SceneAudioBox, scene.SetAudio ? scene.Audio : "");

            SceneCpuToggle.IsChecked = scene.SetCpu;
            SceneGpuToggle.IsChecked = scene.SetGpu;

            // The offset floor depends on the policy, and a slider coerces a value below its minimum:
            // set it first so a saved negative is not flattened to zero as the scene opens.
            SceneGpuCoreSlider.Minimum = NvidiaGpuManager.MinCoreOffset;
            SceneGpuMemorySlider.Minimum = NvidiaGpuManager.MinMemoryOffset;

            SceneGpuCoreSlider.Value = scene.GpuCore;
            SceneGpuMemorySlider.Value = scene.GpuMemory;
            ScenePl1Slider.Value = scene.CpuPl1 > 0 ? scene.CpuPl1 : ScenePl1Slider.Minimum;
            ScenePl2Slider.Value = scene.CpuPl2 > 0 ? scene.CpuPl2 : ScenePl2Slider.Minimum;
        }
        finally
        {
            _loading = false;
        }

        // The ceilings and the driver's ranges are read after the toggles are set.
        UpdateCpuLimits();
        UpdateFanLock();
        UpdateGpuBounds();

        SceneGpuThermalSlider.Value = scene.GpuThermal > 0 ? scene.GpuThermal : SceneGpuThermalSlider.Maximum;
        SceneGpuClockSlider.Value = scene.GpuClock > 0 ? scene.GpuClock : SceneGpuClockSlider.Maximum;

        SceneCpuFields.Visibility = scene.SetCpu ? Visibility.Visible : Visibility.Collapsed;
        SceneGpuFields.Visibility = scene.SetGpu ? Visibility.Visible : Visibility.Collapsed;
        SceneAdvancedToggle.IsChecked = scene.SetCpu || scene.SetGpu;
        SceneAdvancedFields.Visibility = SceneAdvancedToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateSliderLabels();
        UpdateTuningNotes();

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
        _editing.Description = (SceneDescriptionBox.Text ?? "").Trim();
        _editing.SetProfile = true;
        _editing.Profile = TagOf<PowerProfile>(SceneProfileBox);

        _editing.Fan = TagOf<AppFanMode>(SceneFanBox);
        _editing.SetFan = _editing.Fan != AppFanMode.Leave;

        var coolBoost = TagOf<int>(SceneCoolBoostBox);
        _editing.SetCoolBoost = coolBoost >= 0;
        _editing.CoolBoostOn = coolBoost == 1;

        _editing.SetCpu = SceneCpuToggle.IsChecked == true;
        _editing.CpuBoost = TagOf<int>(SceneCpuBoostBox);
        _editing.CpuBoostName = _editing.CpuBoost >= 0 &&
                                SceneCpuBoostBox.SelectedItem is ComboBoxItem { Content: string cpuLabel }
            ? cpuLabel
            : "";

        if (PawnIo.HasAmdCpu)
        {
            if (_editing.SetCpu && SceneCpuLimitsFields.Visibility == Visibility.Visible)
            {
                var ppt = (int)Math.Round(ScenePl1Slider.Value);
                _editing.CpuPl1 = AtSliderMaximum(ScenePl1Slider) ? 0 : ppt;
                _editing.CpuPl2 = ScenePl2Row.Visibility == Visibility.Visible && !AtSliderMaximum(ScenePl2Slider)
                    ? (int)Math.Round(ScenePl2Slider.Value)
                    : 0;
                _editing.CpuTdc = SceneTdcRow.Visibility == Visibility.Visible && !AtSliderMaximum(SceneTdcSlider)
                    ? (int)Math.Round(SceneTdcSlider.Value)
                    : 0;
            }
            else
            {
                _editing.CpuPl1 = 0;
                _editing.CpuPl2 = 0;
                _editing.CpuTdc = 0;
            }
        }
        else if (PawnIo.HasIntelCpu)
        {
            var pl2 = (int)Math.Round(ScenePl2Slider.Value);
            var pl1 = Math.Min((int)Math.Round(ScenePl1Slider.Value), pl2);

            _editing.CpuPl1 = _editing.SetCpu ? pl1 : 0;
            _editing.CpuPl2 = _editing.SetCpu ? pl2 : 0;
            _editing.CpuTdc = 0;
        }
        else
        {
            _editing.CpuPl1 = 0;
            _editing.CpuPl2 = 0;
            _editing.CpuTdc = 0;
        }

        var gpuOn = SceneGpuToggle.IsChecked == true && NvidiaGpuManager.IsClockManagementEnabled();
        _editing.SetGpu = gpuOn;
        _editing.GpuCore = gpuOn ? (int)Math.Round(SceneGpuCoreSlider.Value) : 0;
        _editing.GpuMemory = gpuOn ? (int)Math.Round(SceneGpuMemorySlider.Value) : 0;

        if (gpuOn && SceneGpuThermalSlider.IsEnabled)
            _editing.GpuThermal = AtSliderMaximum(SceneGpuThermalSlider)
                ? 0
                : (int)Math.Round(SceneGpuThermalSlider.Value);

        if (gpuOn && SceneGpuClockSlider.IsEnabled)
            _editing.GpuClock = AtSliderMaximum(SceneGpuClockSlider)
                ? 0
                : (int)Math.Round(SceneGpuClockSlider.Value);

        var audio = TagOf<string>(SceneAudioBox) ?? "";
        _editing.SetAudio = audio.Length > 0;
        _editing.Audio = audio;

        if (_scenes.All(scene => scene.Id != _editing.Id))
            _scenes.Add(_editing);

        var wasActive = string.Equals(_editing.Id, SceneStore.ActiveId, StringComparison.Ordinal);

        SceneStore.Save(_scenes);
        SceneEditor.Visibility = Visibility.Collapsed;
        _editing = null;
        Reload();

        // The scene that is running was just edited: re-apply it, or the machine keeps the bundle it
        // had before the change until something else happens to apply it.
        if (wasActive) SceneStore.SetActive(SceneStore.ActiveId);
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
