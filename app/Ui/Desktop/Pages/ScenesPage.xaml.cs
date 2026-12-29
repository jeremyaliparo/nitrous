using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using Slider = System.Windows.Controls.Slider;
using UserControl = System.Windows.Controls.UserControl;

namespace Nitrous.Ui.Desktop.Pages;

/// <summary>
/// The SCENES page: master-detail layout with an always-open editor, per-setting include
/// checkboxes, auto-switch AC/battery mapping, and a live "If applied now" diff.
/// </summary>
public sealed partial class ScenesPage : UserControl
{
    private List<Scene> _scenes = new();
    private Scene? _editing;
    private string? _snapshot;
    // Sliders raise ValueChanged while XAML is parsed, before named fields exist.
    private bool _loading = true;
    private bool _autoLoading;
    private List<CpuPowerManager.BoostModeOption> _boostModes = new();
    private readonly Dictionary<PowerProfile, RadioButton> _profileButtons = new();
    private PowerProfile _selectedProfile = PowerProfile.Performance;
    private int _sceneGpuClockStock;
    private int _gpuBoundsRequestId;
    private int _cpuLimitsRequestId;
    private bool _gpuThermalTouched;
    private bool _gpuClockTouched;
    private bool _cpuLimitsTouched;
    private bool _limSegTouched;
    private bool _couplingPl;
    private int? _liveBoostAc;
    private int? _liveBoostDc;
    private CpuPowerCap.AmdLimits? _liveAmdLimits;
    private bool _liveRefreshInFlight;
    private DateTime _lastLiveRefresh = DateTime.MinValue;
    private int? _liveGpuThermal;
    private int? _liveGpuClockCap;
    private DateTime _lastGpuLiveRead = DateTime.MinValue;
    private string? _pendingApplyRequest;
    private DateTime _pendingApplyUntil;
    private string _lastActiveId = "";

    public ScenesPage()
    {
        InitializeComponent();
        BuildChoices();
        ScenesScroller.VerticalScrollBarVisibility = SettingsProfile.Get("ShowScrollbars", 1) == 1
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;
        _loading = false;
    }

    internal void SetScrollbars(ScrollBarVisibility mode) => ScenesScroller.VerticalScrollBarVisibility = mode;

    internal void OnShown() => Reload(preserveSelection: true);

    /// <summary>True while another scene may be created without hitting the store's cap.</summary>
    internal static bool CanCreateScene(int savedCount) => SceneStore.CanAdd(savedCount, editingExisting: false);

    /// <summary>Called once a second by the dashboard tick while this page is open.</summary>
    internal void Tick()
    {
        if (_editing is null || SceneDiffRows is null) return;
        RefreshActiveSceneState();
        UpdateDiffAndDirty();
        RefreshLiveValuesAsync();
    }

    /// <summary>Refreshes header/cards/editor badge when the active scene changes externally (Auto-switch); preserves the draft.</summary>
    internal bool RefreshActiveSceneState()
    {
        var active = SceneStore.ActiveId;
        if (string.Equals(active, _lastActiveId, StringComparison.Ordinal)) return false;
        _lastActiveId = active;
        RefreshAutoSwitchBar();
        BuildCards();
        if (_editing is not null) ApplyEditorActiveBadge(_editing.Id == active);
        return true;
    }

    private void ApplyEditorActiveBadge(bool isActive)
    {
        EditorActiveText.Text = isActive ? Loc.T("Active") : Loc.T("Not active");
        EditorActiveDot.SetResourceReference(Shape.FillProperty, isActive ? "SuccessBrush" : "TextMutedBrush");
        EditorActiveText.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "SuccessBrush" : "TextMutedBrush");
        EditorActiveBadge.SetResourceReference(Border.BorderBrushProperty, isActive ? "SuccessSoftBorderBrush" : "DesktopLine2Brush");
    }

    internal static bool ShouldRefreshLiveValues(bool inFlight, TimeSpan sinceLast, bool pendingApply) =>
        !inFlight && sinceLast >= (pendingApply ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(10));

    /// <summary>Boost mode and AMD live limits come from powercfg / the SMU table: read them off-thread, throttled.</summary>
    private void RefreshLiveValuesAsync()
    {
        if (!ShouldRefreshLiveValues(_liveRefreshInFlight, DateTime.UtcNow - _lastLiveRefresh, _pendingApplyRequest is not null)) return;
        _liveRefreshInFlight = true;
        _lastLiveRefresh = DateTime.UtcNow;
        var profile = _selectedProfile;
        _ = Task.Run(() =>
        {
            CpuPowerManager.BoostModeSnapshot? snapshot = null;
            CpuPowerCap.AmdLimits? amd = null;
            try { snapshot = CpuPowerManager.GetBoostModeSnapshot(); } catch { }
            try { if (PawnIo.HasAmdCpu) amd = CpuPowerCap.ReadAmdSnapshot(profile)?.Live; } catch { }
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    _liveRefreshInFlight = false;
                    if (snapshot is not null) { _liveBoostAc = snapshot.AcValue; _liveBoostDc = snapshot.DcValue; }
                    _liveAmdLimits = amd;
                    UpdateDiffAndDirty();
                });
            }
            catch (InvalidOperationException) { _liveRefreshInFlight = false; }
        });
    }

    internal void ShowEditorForCapture()
    {
        Reload(preserveSelection: false);
        if (_scenes.Count > 0) OpenEditor(_scenes[0]);
    }

    /// <summary>GPU toggle enabled strictly follows "Manage GPU tuning"; the note explains it when off.</summary>
    internal static (bool Enabled, bool ShowNote) GpuToggleState(bool manageGpuClocks) =>
        (manageGpuClocks, !manageGpuClocks);

    /// <summary>GPU diff rows only make sense (and only apply) while GPU management is on.</summary>
    internal static bool ShouldShowGpuDiff(bool gpuToggleOn, bool manageGpuClocks) =>
        gpuToggleOn && manageGpuClocks;

    /// <summary>CPU toggle enabled strictly follows "Manage CPU power"; the note explains it when off.</summary>
    internal static (bool Enabled, bool ShowNote) CpuToggleState(bool manageCpuPower) =>
        (manageCpuPower, !manageCpuPower);

    /// <summary>CPU diff rows only make sense (and only apply) while CPU management is on.</summary>
    internal static bool ShouldShowCpuDiff(bool cpuToggleOn, bool manageCpuPower) =>
        cpuToggleOn && manageCpuPower;

    internal static bool CoolBoostDiffers(bool? current, bool desired) =>
        current is { } now && now != desired;

    internal static bool BoostDiffers(int? current, int target) =>
        target >= 0 && current is { } now && now != target;

    internal static string FormatIntelLimits(int pl1, int pl2)
    {
        var parts = new List<string>();
        if (pl1 > 0) parts.Add($"{pl1} W PL1");
        if (pl2 > 0) parts.Add($"{pl2} W PL2");
        return string.Join(" · ", parts);
    }

    internal static string FormatAmdLimits(int pptWatts, int edcAmps, int tdcAmps)
    {
        var parts = new List<string>();
        if (pptWatts > 0) parts.Add($"{pptWatts} W PPT");
        if (edcAmps > 0) parts.Add($"{edcAmps} A EDC");
        if (tdcAmps > 0) parts.Add($"{tdcAmps} A TDC");
        return string.Join(" · ", parts);
    }

    private void RefreshGpuToggleState()
    {
        if (SceneGpuToggle is null || SceneGpuNote is null) return;
        var (enabled, showNote) = GpuToggleState(NvidiaGpuManager.IsClockManagementEnabled());
        SceneGpuToggle.IsEnabled = enabled;
        SceneGpuNote.Visibility = showNote ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshCpuToggleState()
    {
        if (SceneCpuToggle is null || SceneCpuNote is null) return;
        var (enabled, showNote) = CpuToggleState(SettingsManager.Get("ManageCpuPower", 0) == 1);
        SceneCpuToggle.IsEnabled = (_boostModes.Count > 0 || PawnIo.HasSupportedCpu) && enabled;
        SceneCpuNote.Visibility = showNote ? Visibility.Visible : Visibility.Collapsed;
        if (SceneCpuInherit is not null && showNote)
            SceneCpuInherit.Visibility = Visibility.Collapsed;
    }

    private void Reload(bool preserveSelection)
    {
        RefreshGpuToggleState();
        RefreshCpuToggleState();
        _scenes = SceneStore.Load();
        RefreshAutoSwitchBar();
        BuildCards();

        var footer = Loc.T("App rules still fire on their own triggers while a scene is active. Changing one of a scene's settings by hand updates that scene.");
        if (!AcerWmiManager.CoolBoostSupported)
            footer += " " + Loc.T("CoolBoost is not offered because this model does not report it.");
        SceneFooterNote.Text = footer;

        if (_scenes.Count == 0)
        {
            SceneEditor.Visibility = Visibility.Collapsed;
            _editing = null;
            return;
        }

        SceneEditor.Visibility = Visibility.Visible;
        if (preserveSelection && _editing is not null)
        {
            var match = _scenes.FirstOrDefault(s => s.Id == _editing.Id);
            if (match is not null)
            {
                OpenEditor(match);
                return;
            }
        }

        var active = _scenes.FirstOrDefault(s => s.Id == SceneStore.ActiveId) ?? _scenes[0];
        OpenEditor(active);
    }

    private void BuildChoices()
    {
        _profileButtons.Clear();
        SceneProfileButtons.Children.Clear();
        foreach (var profile in ProfileChoices())
        {
            var rb = new RadioButton
            {
                Content = Loc.T(profile.ToString()),
                GroupName = "SceneProfile",
                Tag = profile,
                Foreground = new SolidColorBrush(ProfileDotColor(profile)),
                Height = 24,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 0, 2, 0)
            };
            rb.SetResourceReference(FrameworkElement.StyleProperty, "ProfileSegOption");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                _selectedProfile = profile;
                UpdateCpuLimits();
                UpdateFanLock();
                UpdateDiffAndDirty();
            };
            _profileButtons[profile] = rb;
            SceneProfileButtons.Children.Add(rb);
        }

        SceneCoolBoostOn.Content = Loc.T("On");
        SceneCoolBoostOff.Content = Loc.T("Off");
        SceneCoolBoostRow.Visibility = AcerWmiManager.CoolBoostSupported
            ? Visibility.Visible
            : Visibility.Collapsed;

        SceneCpuBoostBox.Items.Clear();
        SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave unchanged"), Tag = -1 });
        SceneCpuLimitsFields.Visibility = PawnIo.HasSupportedCpu ? Visibility.Visible : Visibility.Collapsed;
        SceneCpuToggle.IsEnabled = PawnIo.HasSupportedCpu;
        LoadBoostModesAsync();

        RefreshGpuToggleState();
        RefreshCpuToggleState();

        SceneAudioBox.Items.Clear();
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            SceneAudioBox.Items.Add(new ComboBoxItem { Content = Loc.T(label), Tag = key });
    }

    private static PowerProfile[] ProfileChoices() => AcerWmiManager.SupportedProfileChoices().ToArray();

    private static Color ProfileDotColor(PowerProfile p) => p switch
    {
        PowerProfile.Eco => Color.FromRgb(0x34, 0xD3, 0x99),
        PowerProfile.Quiet => ThemePalette.Parse(ThemeManager.IsLight ? "#64748B" : "#E2E8F0"),
        PowerProfile.Balanced => Color.FromRgb(0xF5, 0x9E, 0x0B),
        PowerProfile.Performance => Color.FromRgb(0xF4, 0x3F, 0x5E),
        PowerProfile.Turbo => Color.FromRgb(0xA7, 0x8B, 0xFA),
        _ => Color.FromRgb(0x94, 0xA3, 0xB8)
    };

    private void RefreshAutoSwitchBar()
    {
        _autoLoading = true;
        try
        {
            var activeId = SceneStore.ActiveId;
            var active = _scenes.FirstOrDefault(s => s.Id == activeId);
            ActiveSceneNameText.Text = active?.Name ?? Loc.T("None");
            ActiveSceneDot.Fill = new SolidColorBrush(active is { SetProfile: true }
                ? ProfileDotColor(active.Profile)
                : Color.FromRgb(0x88, 0x88, 0x99));

            var autoOn = AutoSwitchOn();
            ScenesAutoSwitchToggle.IsChecked = autoOn;
            ScenesAutoMapPanel.Opacity = autoOn ? 1.0 : 0.38;
            ScenesAutoMapPanel.IsEnabled = autoOn;

            FillSceneCombo(ScenesAcBox, SceneStore.AutoSwitchId(online: true));
            FillSceneCombo(ScenesDcBox, SceneStore.AutoSwitchId(online: false));
        }
        finally
        {
            _autoLoading = false;
        }
    }

    private void FillSceneCombo(ComboBox box, string selectedId)
    {
        box.Items.Clear();
        var selected = 0;
        for (var i = 0; i < _scenes.Count; i++)
        {
            box.Items.Add(new ComboBoxItem { Content = _scenes[i].Name, Tag = _scenes[i].Id });
            if (_scenes[i].Id == selectedId) selected = i;
        }
        if (box.Items.Count > 0) box.SelectedIndex = selected;
    }

    private bool AutoSwitchOn() =>
        DataContext is Nitrous.Ui.DashboardViewModel vm
            ? vm.AutoSwitch
            : SettingsManager.Get("AutoSwitch", 0) == 1;

    private void ScenesAutoSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_autoLoading) return;
        var on = ScenesAutoSwitchToggle.IsChecked == true;
        if (DataContext is Nitrous.Ui.DashboardViewModel vm) vm.AutoSwitch = on;
        else SettingsManager.Save("AutoSwitch", on ? 1 : 0);
        ScenesAutoMapPanel.Opacity = on ? 1.0 : 0.38;
        ScenesAutoMapPanel.IsEnabled = on;
        BuildCards();
    }

    private void ScenesAutoMap_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_autoLoading) return;
        var isAc = ReferenceEquals(sender, ScenesAcBox);
        var box = isAc ? ScenesAcBox : ScenesDcBox;
        if (box.SelectedItem is not ComboBoxItem { Tag: string chosen } || chosen.Length == 0) return;

        SettingsManager.Save(isAc ? SceneStore.AutoSwitchAcKey : SceneStore.AutoSwitchDcKey, chosen);

        var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                       System.Windows.Forms.PowerLineStatus.Online;
        if (AutoSwitchOn() && isAc == isOnline)
        {
            SceneStore.SetActive(chosen);
            RefreshAutoSwitchBar();
        }
        BuildCards();
    }

    private void BuildCards()
    {
        SceneCards.Children.Clear();
        var active = SceneStore.ActiveId;
        _lastActiveId = active;
        var selectedId = _editing?.Id ?? "";
        var autoOn = AutoSwitchOn();
        var acId = SceneStore.AutoSwitchId(online: true);
        var dcId = SceneStore.AutoSwitchId(online: false);

        ScenesCountText.Text = _scenes.Count == 1 ? Loc.T("1 scene") : Loc.F("{0} scenes", _scenes.Count);
        NewSceneButton.IsEnabled = CanCreateScene(_scenes.Count);
        ScenesEmptyText.Visibility = _scenes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var scene in _scenes)
        {
            var isSelected = scene.Id == selectedId;
            var isActive = scene.Id == active;

            var card = new Border
            {
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 10, 11, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            card.SetResourceReference(Border.CornerRadiusProperty, "DesktopInnerRadius");
            card.SetResourceReference(Border.BackgroundProperty, "DesktopPanelInnerBrush");
            card.SetResourceReference(Border.BorderBrushProperty, isSelected ? "AccentDeepBrush" : "DesktopLineBrush");

            var body = new StackPanel();

            var top = new Grid();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var titleText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(scene.Name) ? Loc.T("Untitled") : scene.Name,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 115,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            titleRow.Children.Add(titleText);
            if (autoOn && acId == scene.Id)
                titleRow.Children.Add(MiniChip(Loc.T("AC")));
            if (autoOn && dcId == scene.Id)
                titleRow.Children.Add(MiniChip(Loc.T("DC")));
            top.Children.Add(titleRow);

            if (isActive)
            {
                var badge = new Border
                {
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                    Padding = new Thickness(7, 2, 7, 2),
                    BorderThickness = new Thickness(1)
                };
                badge.SetResourceReference(Border.CornerRadiusProperty, "DesktopControlRadius");
                badge.SetResourceReference(Border.BackgroundProperty, "DesktopPanelBrush");
                badge.SetResourceReference(Border.BorderBrushProperty, "SuccessSoftBorderBrush");
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var activeDot = new Ellipse
                {
                    Width = 5.5,
                    Height = 5.5,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                activeDot.SetResourceReference(Shape.FillProperty, "SuccessBrush");
                sp.Children.Add(activeDot);
                var activeLabel = new TextBlock
                {
                    Text = Loc.T("Active"),
                    FontSize = 8,
                    FontWeight = FontWeights.SemiBold
                };
                activeLabel.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
                sp.Children.Add(activeLabel);
                badge.Child = sp;
                top.Children.Add(badge);
            }
            body.Children.Add(top);

            if (!string.IsNullOrWhiteSpace(scene.Description))
            {
                var descText = new TextBlock
                {
                    Text = scene.Description,
                    FontSize = 8.5,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                descText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                body.Children.Add(descText);
            }

            var chips = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            if (scene.SetProfile) chips.Children.Add(SettingChip(scene.Profile.ToString(), ProfileDotColor(scene.Profile)));
            if (scene.SetFan) chips.Children.Add(SettingChip(Loc.F("{0} fans", scene.Fan), null));
            if (scene.SetCoolBoost) chips.Children.Add(SettingChip(scene.CoolBoostOn ? Loc.T("CoolBoost on") : Loc.T("CoolBoost off"), null));
            if (scene.SetCpu)
            {
                var label = scene.CpuBoost >= 0 ? $"CPU {CpuPowerManager.BoostModeDisplayName(scene.CpuBoost, scene.CpuBoostName)}".TrimEnd() : "CPU";
                chips.Children.Add(SettingChip(label, null));
            }
            if (scene.SetGpu)
                chips.Children.Add(SettingChip($"GPU {NvidiaGpuManager.FormatOffset(scene.GpuCore)}/{NvidiaGpuManager.FormatOffset(scene.GpuMemory)}", null));
            if (scene.SetAudio && !string.IsNullOrWhiteSpace(scene.Audio))
                chips.Children.Add(SettingChip(DtsTrueHarmony.LabelFor(scene.Audio), null));

            if (chips.Children.Count == 0)
            {
                var emptyChipText = new TextBlock
                {
                    Text = Loc.T("Changes nothing yet"),
                    FontSize = 8.5
                };
                emptyChipText.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                chips.Children.Add(emptyChipText);
            }

            body.Children.Add(chips);
            card.Child = body;
            card.MouseLeftButtonUp += (_, _) => OpenEditor(scene);
            SceneCards.Children.Add(card);
        }
    }

    private Border MiniChip(string text)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        b.SetResourceReference(Border.BorderBrushProperty, "DesktopLine2Brush");
        var miniText = new TextBlock { Text = text, FontSize = 7.5 };
        miniText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        b.Child = miniText;
        return b;
    }

    private Border SettingChip(string text, Color? dotColor)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 4)
        };
        b.SetResourceReference(Border.BackgroundProperty, "DesktopPanelBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "DesktopLine2Brush");
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (dotColor is { } c)
            sp.Children.Add(new Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(c)
            });
        var chipLabel = new TextBlock
        {
            Text = text,
            FontSize = 8
        };
        chipLabel.SetResourceReference(TextBlock.ForegroundProperty, dotColor.HasValue ? "TextPrimaryBrush" : "TextMutedBrush");
        sp.Children.Add(chipLabel);
        b.Child = sp;
        return b;
    }

    private void NewScene_Click(object sender, RoutedEventArgs e)
    {
        if (!CanCreateScene(_scenes.Count)) return;
        var created = new Scene { Name = NextName() };
        SceneEditor.Visibility = Visibility.Visible;
        OpenEditor(created);
        SceneNameBox.Focus();
        SceneNameBox.SelectAll();
    }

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
        _cpuLimitsTouched = false;
        _limSegTouched = false;
        var saved = _scenes.Any(candidate => candidate.Id == scene.Id);
        var isActive = scene.Id == SceneStore.ActiveId;

        SceneEditorTitle.Text = "";
        SceneDeleteButton.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        ApplyEditorActiveBadge(isActive);
        EditorApplyButton.Content = isActive ? Loc.T("Re-apply") : Loc.T("Apply");

        _loading = true;
        try
        {
            SceneNameBox.Text = scene.Name;
            SceneDescriptionBox.Text = scene.Description;

            SceneProfileToggle.IsChecked = scene.SetProfile;
            _selectedProfile = scene.Profile;
            if (_profileButtons.TryGetValue(scene.Profile, out var pBtn)) pBtn.IsChecked = true;
            else if (_profileButtons.Values.FirstOrDefault() is { Tag: PowerProfile fallback } first)
            {
                // Unsupported profile: the fallback button is what the editor shows, so keep
                // _selectedProfile in step or a later save/diff reads the stale profile.
                _selectedProfile = fallback;
                first.IsChecked = true;
            }

            SceneFanToggle.IsChecked = scene.SetFan;
            SceneFanAuto.IsChecked = scene.Fan is AppFanMode.Auto or AppFanMode.Leave;
            SceneFanMax.IsChecked = scene.Fan == AppFanMode.Max;
            SceneFanCustom.IsChecked = scene.Fan == AppFanMode.Custom;

            SceneCoolBoostToggle.IsChecked = scene.SetCoolBoost;
            SceneCoolBoostOn.IsChecked = scene.CoolBoostOn;
            SceneCoolBoostOff.IsChecked = !scene.CoolBoostOn;

            SceneAudioToggle.IsChecked = scene.SetAudio && !string.IsNullOrWhiteSpace(scene.Audio);
            SelectTag(SceneAudioBox, string.IsNullOrWhiteSpace(scene.Audio) ? "APO4-Automatic" : scene.Audio);

            var manageCpu = SettingsManager.Get("ManageCpuPower", 0) == 1;
            SceneCpuToggle.IsChecked = scene.SetCpu && manageCpu;
            SelectTag(SceneCpuBoostBox, scene.CpuBoost);
            var hasCaps = scene.CpuPl1 > 0 || scene.CpuPl2 > 0 || scene.CpuTdc > 0;
            SceneLimCapBtn.IsChecked = hasCaps;
            SceneLimModeBtn.IsChecked = !hasCaps;

            SceneGpuToggle.IsChecked = scene.SetGpu;
            SceneGpuCoreSlider.Minimum = NvidiaGpuManager.MinCoreOffset;
            SceneGpuMemorySlider.Minimum = NvidiaGpuManager.MinMemoryOffset;
            SceneGpuCoreSlider.Value = scene.GpuCore;
            SceneGpuMemorySlider.Value = scene.GpuMemory;
            ScenePl1Slider.Value = ClampLimitValue(scene.CpuPl1, ScenePl1Slider.Minimum, ScenePl1Slider.Maximum);
            ScenePl2Slider.Value = ClampLimitValue(scene.CpuPl2, ScenePl2Slider.Minimum, ScenePl2Slider.Maximum);
            SceneTdcSlider.Value = ClampLimitValue(scene.CpuTdc, SceneTdcSlider.Minimum, SceneTdcSlider.Maximum);
            SceneGpuThermalSlider.Value = scene.GpuThermal > 0 ? scene.GpuThermal : SceneGpuThermalSlider.Maximum;
            SceneGpuClockSlider.Value = scene.GpuClock > 0 ? scene.GpuClock : SceneGpuClockSlider.Maximum;
        }
        finally
        {
            _loading = false;
        }

        UpdateIncludeStates();
        RefreshCpuToggleState();
        UpdateCpuLimits();
        UpdateFanLock();
        UpdateGpuBounds();
        UpdateSliderLabels();
        BuildCards();
        _snapshot = DraftSignature();
        UpdateDiffAndDirty();
    }

    private void UpdateIncludeStates()
    {
        if (SceneProfileToggle is null || SceneProfileBody is null || SceneProfileLeave is null ||
            SceneFanToggle is null || SceneFanBody is null || SceneFanLeave is null ||
            SceneCoolBoostToggle is null || SceneCoolBoostBody is null || SceneCoolBoostLeave is null ||
            SceneAudioToggle is null || SceneAudioBody is null || SceneAudioLeave is null ||
            SceneCpuToggle is null || SceneCpuFields is null || SceneCpuInherit is null || SceneCpuCapBox is null ||
            SceneGpuToggle is null || SceneGpuFields is null || SceneGpuInherit is null)
            return;

        var profOn = SceneProfileToggle.IsChecked == true;
        SceneProfileBody.Visibility = profOn ? Visibility.Visible : Visibility.Collapsed;
        SceneProfileLeave.Visibility = profOn ? Visibility.Collapsed : Visibility.Visible;
        SceneProfileLabel.SetResourceReference(TextBlock.ForegroundProperty, profOn ? "TextPrimaryBrush" : "TextMutedBrush");

        var fanOn = SceneFanToggle.IsChecked == true;
        SceneFanBody.Visibility = fanOn ? Visibility.Visible : Visibility.Collapsed;
        SceneFanLeave.Visibility = fanOn ? Visibility.Collapsed : Visibility.Visible;
        SceneFanLabel.SetResourceReference(TextBlock.ForegroundProperty, fanOn ? "TextPrimaryBrush" : "TextMutedBrush");

        var cbOn = SceneCoolBoostToggle.IsChecked == true;
        SceneCoolBoostBody.Visibility = cbOn ? Visibility.Visible : Visibility.Collapsed;
        SceneCoolBoostLeave.Visibility = cbOn ? Visibility.Collapsed : Visibility.Visible;

        var audOn = SceneAudioToggle.IsChecked == true;
        SceneAudioBody.Visibility = audOn ? Visibility.Visible : Visibility.Collapsed;
        SceneAudioLeave.Visibility = audOn ? Visibility.Collapsed : Visibility.Visible;
        SceneAudioLabel.SetResourceReference(TextBlock.ForegroundProperty, audOn ? "TextPrimaryBrush" : "TextMutedBrush");

        var manageCpu = SettingsManager.Get("ManageCpuPower", 0) == 1;
        var cpuOn = SceneCpuToggle.IsChecked == true;
        SceneCpuFields.Visibility = cpuOn && manageCpu ? Visibility.Visible : Visibility.Collapsed;
        SceneCpuInherit.Visibility = !cpuOn && manageCpu ? Visibility.Visible : Visibility.Collapsed;
        SceneCpuLabel.SetResourceReference(TextBlock.ForegroundProperty, cpuOn ? "TextPrimaryBrush" : "TextMutedBrush");
        SceneCpuCapBox.Visibility = SceneLimCapBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var gpuOn = SceneGpuToggle.IsChecked == true;
        SceneGpuFields.Visibility = gpuOn ? Visibility.Visible : Visibility.Collapsed;
        SceneGpuInherit.Visibility = gpuOn ? Visibility.Collapsed : Visibility.Visible;
        SceneGpuLabel.SetResourceReference(TextBlock.ForegroundProperty, gpuOn ? "TextPrimaryBrush" : "TextMutedBrush");
    }

    private void UpdateFanLock()
    {
        if (SceneFanSegBorder is null || SceneFanLockNote is null || SceneFanNote is null ||
            SceneProfileToggle is null || SceneFanCustom is null || SceneFanAuto is null)
            return;

        var locked = SceneProfileToggle.IsChecked == true && AcerWmiManager.FansLockedForMode(_selectedProfile);
        SceneFanSegBorder.IsEnabled = !locked;
        SceneFanSegBorder.Opacity = locked ? 0.45 : 1.0;
        SceneFanLockNote.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        SceneFanNote.Visibility = !locked && SceneFanCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (!locked) return;
        _loading = true;
        try { SceneFanAuto.IsChecked = true; }
        finally { _loading = false; }
    }

    private void UpdateCpuLimits()
    {
        if (!PawnIo.HasSupportedCpu) return;

        if (PawnIo.HasAmdCpu)
        {
            var requestId = ++_cpuLimitsRequestId;
            var cached = CpuPowerCap.AmdCeilingsCached(_selectedProfile);
            if (cached is not null) { ApplyAmdCpuLimits(cached.Value); return; }

            SceneCpuLimitsFields.IsEnabled = false;
            SceneCpuLimitsFields.Visibility = Visibility.Collapsed;
            _ = Task.Run(() =>
            {
                var fetched = CpuPowerCap.AmdCeilings(_selectedProfile);
                try
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (requestId != _cpuLimitsRequestId) return;
                        var wasDirty = WasDirty();
                        if (fetched is { FastWatts: > 0 } mode) ApplyAmdCpuLimits(mode);
                        if (ShouldRebaseline(wasDirty)) _snapshot = DraftSignature();
                        UpdateDiffAndDirty();
                    });
                }
                catch (InvalidOperationException) { }
            });
            return;
        }

        var ceilings = CpuPowerCap.Ceilings(_selectedProfile);
        SceneCpuLimitsFields.IsEnabled = ceilings is not null;
        if (ceilings is not { } intel)
        {
            SceneCpuLimitsFields.Visibility = Visibility.Collapsed;
            return;
        }

        SceneCpuLimitsFields.Visibility = Visibility.Visible;
        ScenePl1Label.Text = Loc.T("Sustained (PL1)");
        ScenePl2Label.Text = Loc.T("Burst (PL2)");
        ScenePl2Row.Visibility = Visibility.Visible;
        SceneTdcRow.Visibility = Visibility.Collapsed;
        _loading = true;
        try
        {
            ScenePl1Slider.Minimum = CpuPowerCap.FloorWatts;
            ScenePl1Slider.Maximum = Math.Max(CpuPowerCap.FloorWatts + 1, intel.Pl1);
            ScenePl2Slider.Minimum = CpuPowerCap.FloorWatts;
            ScenePl2Slider.Maximum = Math.Max(intel.Pl1 + 1, intel.Pl2);
            ScenePl1Slider.Value = ClampLimitValue(_editing?.CpuPl1 ?? 0, ScenePl1Slider.Minimum, ScenePl1Slider.Maximum);
            ScenePl2Slider.Value = ClampLimitValue(_editing?.CpuPl2 ?? 0, ScenePl2Slider.Minimum, ScenePl2Slider.Maximum);
        }
        finally { _loading = false; }
        UpdateSliderLabels();
    }

    /// <summary>A saved cap clamped into the slider range; uncapped (0) sits at Maximum, i.e. no cap.</summary>
    internal static double ClampLimitValue(int saved, double minimum, double maximum) =>
        saved > 0 ? Math.Clamp(saved, minimum, maximum) : maximum;

    /// <summary>
    /// PL1 &lt;= PL2 while dragging: raising PL1 past PL2 pushes PL2 up, lowering PL2 below PL1 pulls PL1 down.
    /// </summary>
    internal static (int Pl1, int Pl2) CouplePl1Pl2(bool changedPl1, int pl1, int pl2) =>
        pl1 <= pl2 ? (pl1, pl2) : changedPl1 ? (pl1, pl1) : (pl2, pl2);

    /// <summary>
    /// Existing caps survive a save unless the user picked limit mode or dragged a limit, or CPU
    /// tuning is off entirely (then caps are cleared with it).
    /// </summary>
    internal static bool ShouldPreserveCaps(bool setCpu, bool limitsTouched) =>
        setCpu && !limitsTouched;

    private void ApplyAmdCpuLimits(CpuPowerCap.AmdCeiling mode)
    {
        SceneCpuLimitsFields.IsEnabled = true;
        SceneCpuLimitsFields.Visibility = Visibility.Visible;
        ScenePl1Label.Text = Loc.T("Package power (PPT)");
        ScenePl2Label.Text = Loc.T("Peak current (EDC)");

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
            else ScenePl2Row.Visibility = Visibility.Collapsed;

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
            else SceneTdcRow.Visibility = Visibility.Collapsed;
        }
        finally { _loading = false; }
        UpdateSliderLabels();
    }

    private void LoadBoostModesAsync()
    {
        _ = Task.Run(() =>
        {
            var snapshot = CpuPowerManager.GetBoostModeSnapshot();
            var options = snapshot.Options.ToList();
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    var wasDirty = WasDirty();
                    _boostModes = options;
                    _liveBoostAc = snapshot.AcValue;
                    _liveBoostDc = snapshot.DcValue;
                    _lastLiveRefresh = DateTime.UtcNow;
                    var prev = _loading;
                    _loading = true;
                    try
                    {
                        var selectedTag = TagOf<int>(SceneCpuBoostBox);
                        SceneCpuBoostBox.Items.Clear();
                        SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave unchanged"), Tag = -1 });
                        foreach (var mode in _boostModes)
                            SceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = mode.Name, Tag = mode.Value });
                        SelectTag(SceneCpuBoostBox, _editing is not null ? _editing.CpuBoost : selectedTag);

                        var cpuAvailable = _boostModes.Count > 0 || PawnIo.HasSupportedCpu;
                        SceneCpuToggle.IsEnabled = cpuAvailable;
                        RefreshCpuToggleState();
                    }
                    finally { _loading = prev; }
                    if (ShouldRebaseline(wasDirty)) _snapshot = DraftSignature();
                    UpdateDiffAndDirty();
                });
            }
            catch (InvalidOperationException) { }
        });
    }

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
        finally { _loading = false; }

        _ = Task.Run(() =>
        {
            var thermal = GpuThermalTarget.Read();
            var maxClock = GpuClockLimit.MaximumMhz();
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (requestId != _gpuBoundsRequestId) return;
                    var wasDirty = WasDirty();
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
                        else SceneGpuThermalSlider.IsEnabled = false;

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
                    finally { _loading = false; }
                    if (ShouldRebaseline(wasDirty)) _snapshot = DraftSignature();
                    UpdateSliderLabels();
                    UpdateDiffAndDirty();
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    private double SceneClockCeiling() =>
        _sceneGpuClockStock > 0
            ? GpuClockLimit.CeilingFor(_sceneGpuClockStock, (int)Math.Round(SceneGpuCoreSlider.Value))
            : SceneGpuClockSlider.Maximum;

    private static bool AtSliderMaximum(Slider slider) =>
        Math.Abs(slider.Value - slider.Maximum) < 0.5;

    internal static bool EditorActionsEnabled(bool dirty, bool unsaved) => dirty || unsaved;

    internal static bool ShouldShowApplied(bool isActive, bool dirty, bool unsaved, int diffCount, bool pendingApply = false) =>
        isActive && !dirty && !unsaved && (diffCount == 0 || pendingApply);

    private void MarkPendingApply()
    {
        _pendingApplyRequest = SceneStore.Request;
        _pendingApplyUntil = DateTime.UtcNow.AddSeconds(3);
        _lastLiveRefresh = DateTime.MinValue;
    }

    internal static bool ShouldRebaseline(bool wasDirty) => !wasDirty;

    internal static bool IsUnsavedScene(string? editingId, IEnumerable<string> savedIds) =>
        editingId is not null && !savedIds.Contains(editingId);

    private bool IsUnsavedEdit() =>
        _editing is not null && IsUnsavedScene(_editing.Id, _scenes.Select(s => s.Id));

    private bool WasDirty() =>
        _snapshot is not null && !string.Equals(_snapshot, DraftSignature(), StringComparison.Ordinal);

    private void IncludeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateIncludeStates();
        UpdateFanLock();
        UpdateDiffAndDirty();
    }

    private void SceneCpu_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateIncludeStates();
        UpdateCpuLimits();
        UpdateSliderLabels();
        UpdateDiffAndDirty();
    }

    private void SceneGpu_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateIncludeStates();
        if (SceneGpuToggle.IsChecked == true) UpdateGpuBounds();
        UpdateDiffAndDirty();
    }

    private void SceneFanSeg_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateFanLock();
        UpdateDiffAndDirty();
    }

    private void SceneCoolBoostSeg_Changed(object sender, RoutedEventArgs e) { if (!_loading) UpdateDiffAndDirty(); }
    private void SceneLimSeg_Changed(object sender, RoutedEventArgs e) { if (!_loading) { _limSegTouched = true; UpdateIncludeStates(); UpdateDiffAndDirty(); } }
    private void EditorField_Changed(object sender, TextChangedEventArgs e) { if (!_loading) UpdateDiffAndDirty(); }
    private void EditorCombo_Changed(object sender, SelectionChangedEventArgs e) { if (!_loading) UpdateDiffAndDirty(); }

    private void ScenePl1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading && !_couplingPl && !PawnIo.HasAmdCpu)
        {
            _cpuLimitsTouched = true;
            var (pl1, pl2) = CouplePl1Pl2(true, (int)Math.Round(ScenePl1Slider.Value), (int)Math.Round(ScenePl2Slider.Value));
            if (pl2 != (int)Math.Round(ScenePl2Slider.Value))
            {
                _couplingPl = true;
                try { ScenePl2Slider.Value = pl2; } finally { _couplingPl = false; }
            }
        }
        UpdateSliderLabels();
        if (!_loading) UpdateDiffAndDirty();
    }
    private void ScenePl2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading && !_couplingPl && !PawnIo.HasAmdCpu)
        {
            _cpuLimitsTouched = true;
            var (pl1, _) = CouplePl1Pl2(false, (int)Math.Round(ScenePl1Slider.Value), (int)Math.Round(ScenePl2Slider.Value));
            if (pl1 != (int)Math.Round(ScenePl1Slider.Value))
            {
                _couplingPl = true;
                try { ScenePl1Slider.Value = pl1; } finally { _couplingPl = false; }
            }
        }
        UpdateSliderLabels();
        if (!_loading) UpdateDiffAndDirty();
    }
    private void SceneTdc_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_loading) _cpuLimitsTouched = true; UpdateSliderLabels(); if (!_loading) UpdateDiffAndDirty(); }
    private void SceneGpuCore_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sceneGpuClockStock > 0)
        {
            var atMax = AtSliderMaximum(SceneGpuClockSlider);
            SceneGpuClockSlider.Maximum = SceneClockCeiling();
            if (atMax) SceneGpuClockSlider.Value = SceneGpuClockSlider.Maximum;
        }
        UpdateSliderLabels();
        if (!_loading) UpdateDiffAndDirty();
    }
    private void SceneGpuMemory_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { UpdateSliderLabels(); if (!_loading) UpdateDiffAndDirty(); }
    private void SceneGpuThermal_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_loading) _gpuThermalTouched = true; UpdateSliderLabels(); if (!_loading) UpdateDiffAndDirty(); }
    private void SceneGpuClock_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_loading) _gpuClockTouched = true; UpdateSliderLabels(); if (!_loading) UpdateDiffAndDirty(); }

    private void UpdateSliderLabels()
    {
        if (ScenePl1Text is null || ScenePl2Text is null || SceneTdcText is null ||
            SceneGpuCoreText is null || SceneGpuMemoryText is null ||
            SceneGpuThermalText is null || SceneGpuClockText is null)
            return;

        ScenePl1Text.Text = Loc.F("{0} W", (int)Math.Round(ScenePl1Slider.Value));
        ScenePl2Text.Text = PawnIo.HasAmdCpu
            ? Loc.F("{0} A", (int)Math.Round(ScenePl2Slider.Value))
            : Loc.F("{0} W", (int)Math.Round(ScenePl2Slider.Value));
        SceneTdcText.Text = Loc.F("{0} A", (int)Math.Round(SceneTdcSlider.Value));
        SceneGpuCoreText.Text = Loc.F("{0} MHz", NvidiaGpuManager.FormatOffset((int)Math.Round(SceneGpuCoreSlider.Value)));
        SceneGpuMemoryText.Text = Loc.F("{0} MHz", NvidiaGpuManager.FormatOffset((int)Math.Round(SceneGpuMemorySlider.Value)));
        SceneGpuThermalText.Text = AtSliderMaximum(SceneGpuThermalSlider) ? Loc.T("Default") : Loc.F("{0} °C", (int)Math.Round(SceneGpuThermalSlider.Value));
        SceneGpuClockText.Text = AtSliderMaximum(SceneGpuClockSlider) ? Loc.T("No cap") : Loc.F("{0} MHz", (int)Math.Round(SceneGpuClockSlider.Value));
    }

    private AppFanMode SelectedFanMode() =>
        SceneFanMax.IsChecked == true ? AppFanMode.Max
        : SceneFanCustom.IsChecked == true ? AppFanMode.Custom
        : AppFanMode.Auto;

    private string DraftSignature()
    {
        if (_editing is null) return "";
        return string.Join("|",
            (SceneNameBox.Text ?? "").Trim(),
            (SceneDescriptionBox.Text ?? "").Trim(),
            SceneProfileToggle.IsChecked == true, _selectedProfile,
            SceneFanToggle.IsChecked == true, SelectedFanMode(),
            SceneCoolBoostToggle.IsChecked == true, SceneCoolBoostOn.IsChecked == true,
            SceneAudioToggle.IsChecked == true, TagOf<string>(SceneAudioBox) ?? "",
            SceneCpuToggle.IsChecked == true, TagOf<int>(SceneCpuBoostBox),
            SceneLimCapBtn.IsChecked == true,
            (int)Math.Round(ScenePl1Slider.Value), (int)Math.Round(ScenePl2Slider.Value), (int)Math.Round(SceneTdcSlider.Value),
            SceneGpuToggle.IsChecked == true,
            (int)Math.Round(SceneGpuCoreSlider.Value), (int)Math.Round(SceneGpuMemorySlider.Value),
            (int)Math.Round(SceneGpuThermalSlider.Value), (int)Math.Round(SceneGpuClockSlider.Value));
    }

    /// <summary>
    /// Live GPU thermal target / clock cap for the diff, cached for 2 s. Never reads the dGPU
    /// while it is asleep - that would wake it just to decide whether a scene differs.
    /// </summary>
    private (int? Thermal, int? ClockCap) ReadGpuLiveCached()
    {
        if (GpuPowerState.IsAsleep) return (null, null);

        if (DateTime.UtcNow - _lastGpuLiveRead >= TimeSpan.FromSeconds(2))
        {
            _lastGpuLiveRead = DateTime.UtcNow;
            _liveGpuThermal = GpuPowerState.IsAsleep ? null : GpuThermalTarget.Read()?.Current;
            _liveGpuClockCap = GpuPowerState.IsAsleep ? null : GpuClockLimit.CurrentCapMhz();
        }

        return (_liveGpuThermal, _liveGpuClockCap);
    }

    private void UpdateDiffAndDirty()
    {
        if (_editing is null || SceneDiffRows is null) return;

        var isActive = _editing.Id == SceneStore.ActiveId;
        SceneDiffHeader.Text = isActive ? Loc.T("Applying again would change") : Loc.T("If applied now");
        SceneDiffRows.Children.Clear();

        var curProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var curFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile fp)
            ? (fp == FanProfile.Medium ? AppFanMode.Custom : fp == FanProfile.Max ? AppFanMode.Max : AppFanMode.Auto)
            : AppFanMode.Auto;
        var curAudio = DtsTrueHarmony.LabelFor(DtsTrueHarmony.ReadCached()?.CurrentBase ?? "");
        var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                       System.Windows.Forms.PowerLineStatus.Online;
        var manageCpu = SettingsManager.Get("ManageCpuPower", 0) == 1;

        var diffs = new List<(string Field, string From, string To)>();

        if (SceneProfileToggle.IsChecked == true && _selectedProfile != curProfile)
            diffs.Add((Loc.T("Power mode"), Loc.T(curProfile.ToString()), Loc.T(_selectedProfile.ToString())));

        if (SceneFanToggle.IsChecked == true)
        {
            var targetFan = SceneProfileToggle.IsChecked == true && AcerWmiManager.FansLockedForMode(_selectedProfile)
                ? AppFanMode.Auto
                : SelectedFanMode();
            if (targetFan != curFan)
                diffs.Add((Loc.T("Fans"), Loc.T(curFan.ToString()), Loc.T(targetFan.ToString())));
        }

        if (SceneCoolBoostToggle.IsChecked == true && AcerWmiManager.CoolBoostSupported)
        {
            var desiredCool = SceneCoolBoostOn.IsChecked == true;
            var curCool = AcerWmiManager.GetCoolBoost();
            if (CoolBoostDiffers(curCool, desiredCool))
            {
                diffs.Add((Loc.T("CoolBoost"),
                    curCool == true ? Loc.T("On") : Loc.T("Off"),
                    desiredCool ? Loc.T("On") : Loc.T("Off")));
            }
        }

        if (ShouldShowCpuDiff(SceneCpuToggle.IsChecked == true, manageCpu))
        {
            var targetBoost = TagOf<int>(SceneCpuBoostBox);
            var liveBoost = isOnline ? _liveBoostAc : _liveBoostDc;
            if (BoostDiffers(liveBoost, targetBoost))
            {
                var targetName = SceneCpuBoostBox.SelectedItem is ComboBoxItem { Content: string s } ? s : "";
                diffs.Add((Loc.T("CPU boost"),
                    CpuPowerManager.BoostModeDisplayName(liveBoost!.Value, ""),
                    CpuPowerManager.BoostModeDisplayName(targetBoost, targetName)));
            }
        }

        if (SceneAudioToggle.IsChecked == true && TagOf<string>(SceneAudioBox) is { Length: > 0 } audKey)
        {
            var toLabel = DtsTrueHarmony.LabelFor(audKey);
            if (!string.Equals(toLabel, curAudio, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(toLabel))
                diffs.Add((Loc.T("Sound"), string.IsNullOrEmpty(curAudio) ? "—" : curAudio, toLabel));
        }

        if (ShouldShowCpuDiff(SceneCpuToggle.IsChecked == true, manageCpu) && SceneLimCapBtn.IsChecked == true && SceneCpuLimitsFields.Visibility == Visibility.Visible)
        {
            var parts = new List<string>();
            string fromText;
            if (PawnIo.HasAmdCpu)
            {
                if (!AtSliderMaximum(ScenePl1Slider)) parts.Add($"{ScenePl1Slider.Value:0} W PPT");
                if (ScenePl2Row.Visibility == Visibility.Visible && !AtSliderMaximum(ScenePl2Slider)) parts.Add($"{ScenePl2Slider.Value:0} A EDC");
                if (SceneTdcRow.Visibility == Visibility.Visible && !AtSliderMaximum(SceneTdcSlider)) parts.Add($"{SceneTdcSlider.Value:0} A TDC");
                fromText = _liveAmdLimits is { } live
                    ? FormatAmdLimits(live.PptWatts, live.EdcAmps, live.TdcAmps)
                    : "";
            }
            else
            {
                if (!AtSliderMaximum(ScenePl1Slider)) parts.Add($"{ScenePl1Slider.Value:0} W PL1");
                if (!AtSliderMaximum(ScenePl2Slider)) parts.Add($"{ScenePl2Slider.Value:0} W PL2");
                fromText = CpuPowerCap.Applied() is { } applied
                    ? FormatIntelLimits(applied.Pl1, applied.Pl2)
                    : "";
            }
            if (parts.Count > 0)
                diffs.Add((Loc.T("CPU limits"),
                    string.IsNullOrEmpty(fromText) ? Loc.T("Mode") : fromText,
                    string.Join(" · ", parts)));
        }

        if (ShouldShowGpuDiff(SceneGpuToggle.IsChecked == true, NvidiaGpuManager.IsClockManagementEnabled()))
        {
            var gParts = new List<string>
            {
                $"GPU {NvidiaGpuManager.FormatOffset((int)Math.Round(SceneGpuCoreSlider.Value))}/{NvidiaGpuManager.FormatOffset((int)Math.Round(SceneGpuMemorySlider.Value))}"
            };
            if (!GpuPowerState.IsAsleep)
            {
                var (thermalNow, capNow) = ReadGpuLiveCached();
                if (SceneGpuThermalSlider.IsEnabled && !AtSliderMaximum(SceneGpuThermalSlider))
                    gParts.Add($"{SceneGpuThermalSlider.Value:0} °C thermal");
                if (SceneGpuClockSlider.IsEnabled && !AtSliderMaximum(SceneGpuClockSlider))
                    gParts.Add($"{SceneGpuClockSlider.Value:0} MHz cap");
                var fromParts = new List<string>();
                if (thermalNow is { } tc) fromParts.Add($"{tc} °C thermal");
                if (capNow is > 0) fromParts.Add($"{capNow} MHz cap");
                diffs.Add((Loc.T("GPU tuning"),
                    fromParts.Count > 0 ? string.Join(" · ", fromParts) : Loc.T("Current"),
                    string.Join(" · ", gParts)));
            }
            else
            {
                // Asleep: show the intended offsets only - no dGPU read may wake it for a diff.
                diffs.Add((Loc.T("GPU tuning"), Loc.T("Current"), string.Join(" · ", gParts)));
            }
        }

        if (diffs.Count == 0)
        {
            var diffEmpty = new TextBlock
            {
                Text = Loc.T("Nothing. This scene already matches what the machine is running."),
                FontSize = 9
            };
            diffEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            SceneDiffRows.Children.Add(diffEmpty);
        }
        else
        {
            foreach (var (field, from, to) in diffs)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                var fieldTb = new TextBlock { Text = field, Width = 86, FontSize = 9 };
                fieldTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                row.Children.Add(fieldTb);
                var oldTb = new TextBlock { Text = from, FontSize = 9, TextDecorations = TextDecorations.Strikethrough };
                oldTb.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                row.Children.Add(oldTb);
                var arrowTb = new TextBlock { Text = "  →  ", FontSize = 9 };
                arrowTb.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                row.Children.Add(arrowTb);
                var newTb = new TextBlock { Text = to, FontSize = 9, FontWeight = FontWeights.SemiBold };
                newTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                row.Children.Add(newTb);
                SceneDiffRows.Children.Add(row);
            }
        }

        var dirty = _snapshot is not null && !string.Equals(_snapshot, DraftSignature(), StringComparison.Ordinal);
        var unsaved = _editing is not null && _scenes.All(s => s.Id != _editing.Id);
        var actionsEnabled = EditorActionsEnabled(dirty, unsaved);
        SceneDirtyText.Visibility = actionsEnabled ? Visibility.Visible : Visibility.Collapsed;
        SceneSaveButton.IsEnabled = actionsEnabled;
        SceneCancelButton.IsEnabled = actionsEnabled;

        if (_pendingApplyRequest is null || _pendingApplyRequest != SceneStore.Request || diffs.Count == 0 || DateTime.UtcNow >= _pendingApplyUntil)
            _pendingApplyRequest = null;
        var pendingApply = _pendingApplyRequest is not null && isActive && !dirty && !unsaved;

        if (ShouldShowApplied(isActive, dirty, unsaved, diffs.Count, pendingApply))
        {
            EditorApplyButton.Content = Loc.T("Applied");
            EditorApplyButton.IsEnabled = false;
        }
        else
        {
            EditorApplyButton.IsEnabled = true;
            EditorApplyButton.Content = Loc.T(isActive ? "Re-apply" : "Apply");
        }
    }

    private void EditorApply_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;
        if (SceneSaveButton.IsEnabled || IsUnsavedEdit())
        {
            if (!SaveCurrent(reapplyIfActive: false)) return;
        }
        SceneStore.SetActive(_editing.Id);
        MarkPendingApply();
        Reload(preserveSelection: true);
    }

    private void SaveScene_Click(object sender, RoutedEventArgs e) => SaveCurrent();

    private bool SaveCurrent(bool reapplyIfActive = true)
    {
        if (_editing is null) return false;

        var name = (SceneNameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            SceneEditorTitle.Text = Loc.T("A scene needs a name");
            SceneNameBox.Focus();
            return false;
        }

        if (_scenes.Any(scene => scene.Id != _editing.Id &&
                                 string.Equals(scene.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            SceneEditorTitle.Text = Loc.T("That name is already taken");
            SceneNameBox.Focus();
            return false;
        }

        // Reject a new scene at the cap here, before Save() would silently truncate it away
        // (leaving a phantom activation for a scene that was never stored).
        var isNewScene = _scenes.All(scene => scene.Id != _editing.Id);
        if (isNewScene && !CanCreateScene(_scenes.Count))
        {
            SceneEditorTitle.Text = Loc.T("Scene limit reached");
            return false;
        }

        _editing.Name = name;
        _editing.Description = (SceneDescriptionBox.Text ?? "").Trim();
        _editing.SetProfile = SceneProfileToggle.IsChecked == true;
        _editing.Profile = _selectedProfile;

        _editing.SetFan = SceneFanToggle.IsChecked == true;
        _editing.Fan = _editing.SetFan ? SelectedFanMode() : AppFanMode.Leave;

        _editing.SetCoolBoost = SceneCoolBoostToggle.IsChecked == true && AcerWmiManager.CoolBoostSupported;
        _editing.CoolBoostOn = SceneCoolBoostOn.IsChecked == true;

        if (SettingsManager.Get("ManageCpuPower", 0) == 1)
        {
            _editing.SetCpu = SceneCpuToggle.IsChecked == true;
            _editing.CpuBoost = TagOf<int>(SceneCpuBoostBox);
            _editing.CpuBoostName = _editing.CpuBoost >= 0
                ? CpuPowerManager.CanonicalBoostModeName(
                    _editing.CpuBoost,
                    SceneCpuBoostBox.SelectedItem is ComboBoxItem { Content: string cpuLabel } ? cpuLabel : "")
                : "";

            var capOn = _editing.SetCpu && SceneLimCapBtn.IsChecked == true && SceneCpuLimitsFields.Visibility == Visibility.Visible;
            var limitsTouched = _cpuLimitsTouched || _limSegTouched;
            if (ShouldPreserveCaps(_editing.SetCpu, limitsTouched) && !capOn)
            {
                // Limits fields hidden (or mode untouched) and nothing edited: keep the saved caps
                // rather than zeroing them just because the sliders were never shown.
            }
            else if (PawnIo.HasAmdCpu && capOn)
            {
                _editing.CpuPl1 = AtSliderMaximum(ScenePl1Slider) ? 0 : (int)Math.Round(ScenePl1Slider.Value);
                _editing.CpuPl2 = ScenePl2Row.Visibility == Visibility.Visible && !AtSliderMaximum(ScenePl2Slider) ? (int)Math.Round(ScenePl2Slider.Value) : 0;
                _editing.CpuTdc = SceneTdcRow.Visibility == Visibility.Visible && !AtSliderMaximum(SceneTdcSlider) ? (int)Math.Round(SceneTdcSlider.Value) : 0;
            }
            else if (PawnIo.HasIntelCpu && capOn)
            {
                var pl2 = (int)Math.Round(ScenePl2Slider.Value);
                _editing.CpuPl1 = Math.Min((int)Math.Round(ScenePl1Slider.Value), pl2);
                _editing.CpuPl2 = pl2;
                _editing.CpuTdc = 0;
            }
            else
            {
                _editing.CpuPl1 = 0;
                _editing.CpuPl2 = 0;
                _editing.CpuTdc = 0;
            }

        }

        var gpuOn = SceneGpuToggle.IsChecked == true && NvidiaGpuManager.IsClockManagementEnabled();
        _editing.SetGpu = gpuOn;
        _editing.GpuCore = gpuOn ? (int)Math.Round(SceneGpuCoreSlider.Value) : 0;
        _editing.GpuMemory = gpuOn ? (int)Math.Round(SceneGpuMemorySlider.Value) : 0;
        if (gpuOn && SceneGpuThermalSlider.IsEnabled)
            _editing.GpuThermal = AtSliderMaximum(SceneGpuThermalSlider) ? 0 : (int)Math.Round(SceneGpuThermalSlider.Value);
        if (gpuOn && SceneGpuClockSlider.IsEnabled)
            _editing.GpuClock = AtSliderMaximum(SceneGpuClockSlider) ? 0 : (int)Math.Round(SceneGpuClockSlider.Value);

        var audio = SceneAudioToggle.IsChecked == true ? (TagOf<string>(SceneAudioBox) ?? "") : "";
        _editing.SetAudio = audio.Length > 0;
        _editing.Audio = audio;

        if (_scenes.All(scene => scene.Id != _editing.Id))
            _scenes.Add(_editing);

        var wasActive = string.Equals(_editing.Id, SceneStore.ActiveId, StringComparison.Ordinal);
        SceneStore.Save(_scenes);
        // EditorApply re-applies and reloads itself; doing both here would double-apply.
        if (reapplyIfActive)
        {
            Reload(preserveSelection: true);
            if (wasActive)
            {
                SceneStore.SetActive(SceneStore.ActiveId);
                MarkPendingApply();
                UpdateDiffAndDirty();
            }
        }
        return true;
    }

    private void CancelScene_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;
        var saved = _scenes.FirstOrDefault(s => s.Id == _editing.Id);
        if (saved is not null) OpenEditor(saved);
        else Reload(preserveSelection: false);
    }

    private void DeleteScene_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;
        var answer = MessageBox.Show(
            Loc.F("Delete the scene \"{0}\"?", _editing.Name),
            Loc.T("Scenes"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _scenes.RemoveAll(scene => scene.Id == _editing.Id);
        SceneStore.Save(_scenes);
        _editing = null;
        Reload(preserveSelection: false);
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

    private static T? TagOf<T>(ComboBox box) =>
        box.SelectedItem is ComboBoxItem item && item.Tag is T value ? value : default;
}
