using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nitrous.Diagnostics;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Nitrous.Ui.Desktop.Pages;

/// <summary>The LIGHT page: live preview, preset editor, single-selector sync, and behaviour.</summary>
public sealed partial class LightPage : UserControl
{
    private readonly LightingSection _light = new();
    private bool _lightLoading = true;
    private int _showVersion;
    private bool _shown;
    private string? _pendingPreset;
    private KeyboardColor _globalColour = KeyboardColor.FromHex("#B388FF");
    private KeyboardColor _logoColour = KeyboardColor.FromHex("#B388FF");
    private int _selectedZone = 9; // 0..3 or 9 for ALL

    public LightPage()
    {
        InitializeComponent();

        SoundModeBox.Items.Add(Loc.T("Peak"));
        SoundModeBox.Items.Add(Loc.T("Spectrum"));
        SoundModeBox.Items.Add(Loc.T("Beat"));
        SoundModeBox.Items.Add(Loc.T("Vibe"));

        SyncTargetBox.Items.Add(Loc.T("Keyboard"));
        SyncTargetBox.Items.Add(Loc.T("Keyboard + lid logo"));

        Scroller.VerticalScrollBarVisibility = SettingsProfile.Get("ShowScrollbars", 1) == 1
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;
    }

    internal void SetScrollbars(ScrollBarVisibility mode) => Scroller.VerticalScrollBarVisibility = mode;

    internal void ShowArea(bool logo)
    {
        if (!_shown)
        {
            _pendingPreset = logo ? "logo" : "area";
            return;
        }

        LightAreaTab.IsChecked = true;
        if (logo) AreaLogoTab.IsChecked = true;
    }

    internal void EnableScreenSync()
    {
        if (!_shown)
        {
            _pendingPreset = "sync";
            return;
        }

        SyncScreenTab.IsChecked = true;
    }

    internal bool IsLoading => _lightLoading;

    internal void OnShown()
    {
        KeyboardPreview.IsActive = true;
        var version = ++_showVersion;
        _lightLoading = true;
        _ = LoadLightAsync(version);
    }

    private async Task LoadLightAsync(int version)
    {
        try
        {
            await Task.Run(() => _light.Load());
            if (version != _showVersion) return;

            var ok = _light.Available;
            LightContent.IsEnabled = ok;
            LightStatusTag.Text = ok ? Loc.T("Controller ready") : Loc.T("No controller");
            var statusKey = ok ? "SuccessBrush" : "WarnBrush";
            LightStatusTag.SetResourceReference(TextBlock.ForegroundProperty, statusKey);
            LightStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, statusKey);
            LightStatusBadge.SetResourceReference(Border.BorderBrushProperty, ok ? "SuccessSoftBorderBrush" : "WarnBannerBorderBrush");

            var effects = _light.DynamicEffects;
            KbEffectBox.ItemsSource = effects.Select(e => Loc.T(e.Name)).ToList();
            GlobalEffectBox.ItemsSource = _light.EffectChoices.Select(e => Loc.T(e.Name)).ToList();
            LogoEffectBox.ItemsSource = LightingSection.LogoEffects.Select(e => Loc.T(e.Name)).ToList();

            var savedEffect = SettingsManager.Get("KbEffect", "Wave");
            KbEffectBox.SelectedIndex = EffectIndex(effects, savedEffect);

            var globalName = SettingsManager.Get("KbGlobal_Effect", "Static");
            GlobalEffectBox.SelectedIndex = EffectIndex(_light.EffectChoices, globalName);

            var logoName = SettingsManager.Get("KbLogo_Effect", "Static");
            LogoEffectBox.SelectedIndex = EffectIndex(LightingSection.LogoEffects, logoName);

            _globalColour = KeyboardColor.FromHex(SettingsManager.Get("KbGlobal_Color", _light.Zone(0).ToHex()));
            _logoColour = KeyboardColor.FromHex(SettingsManager.Get("KbLogo_Color", _light.Zone(0).ToHex()));

            GlobalBrightnessSlider.Value = Math.Clamp(SettingsManager.Get("KbGlobal_Brightness", 100), 0, 100);
            GlobalSpeedSlider.Value = Math.Clamp(SettingsManager.Get("KbGlobal_Speed", 3), 1, 5);
            KbBrightnessSlider.Value = Math.Clamp(SettingsManager.Get("KbBrightness", 100), 0, 100);
            KbSpeedSlider.Value = Math.Clamp(SettingsManager.Get("KbSpeed", 4), 1, 9);
            LogoBrightnessSlider.Value = Math.Clamp(SettingsManager.Get("KbLogo_Brightness", 100), 0, 100);
            LogoSpeedSlider.Value = Math.Clamp(SettingsManager.Get("KbLogo_Speed", 3), 1, 5);
            SaturationSlider.Value = _light.Saturation;
            FloorSlider.Value = _light.SyncFloor;
            SensitivitySlider.Value = _light.SoundSensitivity;

            GlobalBrightnessText.Text = FormatBrightness(GlobalBrightnessSlider.Value);
            GlobalSpeedText.Text = $"{GlobalSpeedSlider.Value:0}";
            KbBrightnessText.Text = FormatBrightness(KbBrightnessSlider.Value);
            KbSpeedText.Text = $"{KbSpeedSlider.Value:0}";
            LogoBrightnessText.Text = FormatBrightness(LogoBrightnessSlider.Value);
            LogoSpeedText.Text = $"{LogoSpeedSlider.Value:0}";
            SaturationText.Text = $"{SaturationSlider.Value:0}%";
            FloorText.Text = $"{FloorSlider.Value:0}%";
            SensitivityText.Text = $"{SensitivitySlider.Value:0}";

            var isScreen = _light.SyncEnabled && _light.SyncSource != LightingSync.SourceSound;
            var isSound = _light.SyncEnabled && _light.SyncSource == LightingSync.SourceSound;
            if (_pendingPreset == "sync") { isScreen = true; isSound = false; }

            SyncScreenTab.IsChecked = isScreen;
            SyncSoundTab.IsChecked = isSound;
            SyncOffTab.IsChecked = !isScreen && !isSound;

            TogBlinkOnMode.IsChecked = _light.BlinkOnMode;
            TogScreenPulse.IsChecked = _light.ScreenPulse;

            var appliedSource = SettingsManager.Get("KbLightingSource", "Global");
            var areaApplied = string.Equals(appliedSource, "Area", StringComparison.OrdinalIgnoreCase);
            LightGlobalTab.IsChecked = !areaApplied;
            LightAreaTab.IsChecked = areaApplied;

            if (_pendingPreset is "area" or "logo")
            {
                LightGlobalTab.IsChecked = false;
                LightAreaTab.IsChecked = true;
                if (_pendingPreset == "logo") AreaLogoTab.IsChecked = true;
            }

            var style = SettingsManager.Get("KbStyle", "Static");
            KbStaticTab.IsChecked = style != "Dynamic";
            KbDynamicTab.IsChecked = style == "Dynamic";

            var zonedVisibility = _light.Zoned ? Visibility.Visible : Visibility.Collapsed;
            Zone2Btn.Visibility = zonedVisibility;
            Zone3Btn.Visibility = zonedVisibility;
            Zone4Btn.Visibility = zonedVisibility;
            ZoneAllBtn.Visibility = zonedVisibility;
            ZoneAllBtn.IsEnabled = _light.Zoned;
            ZoneLabelsGrid.Visibility = zonedVisibility;
            ZoneHint.Text = _light.Zoned
                ? Loc.T("This keyboard reports four zones, so each takes its own colour.")
                : Loc.T("This keyboard has a single colour, so one colour applies to the whole keyboard.");

            UpdateLogoPanels();

            var soundMode = SettingsManager.Get("KbSoundMode", LightingSync.SoundModeSpectrum);
            SoundModeBox.SelectedIndex = soundMode == LightingSync.SoundModePeak ? 0
                : soundMode == LightingSync.SoundModeBeat ? 2
                : soundMode == LightingSync.SoundModeVibe ? 3
                : 1;

            var target = LightingSync.NormalizeTarget(
                SettingsManager.Get("KbSyncTarget", LightingSync.TargetBoth));
            SyncTargetBox.SelectedIndex = target == LightingSync.TargetKeyboard ? 0 : 1;

            UpdateLightingPanels();
            UpdateSyncPanels();
            UpdateLightingInteractivity();
            UpdateEffectControlStates();
            RefreshLightingPreview();
            PaintColourButtons();

            _shown = true;
            _pendingPreset = null;
        }
        catch (Exception ex)
        {
            Logger.Warn("Light page: could not load the lighting settings.", ex);
        }
        finally
        {
            if (version == _showVersion) _lightLoading = false;
        }
    }

    internal void OnHidden()
    {
        _showVersion++;
        KeyboardPreview.IsActive = false;
    }

    private static string FormatBrightness(double value) =>
        value <= 0.5 ? $"0% · {Loc.T("off")}" : $"{value:0}%";

    private void UpdateLightingPanels()
    {
        LogoRecheckBtn.Visibility = KeyboardLighting.HasLidDevice ? Visibility.Visible : Visibility.Collapsed;
        LogoRecheckBtn.Content = Loc.X(SettingsManager.Get("KbLogoAvailable", -1) < 0 ? "S0623" : "S0404");
        var area = LightAreaTab.IsChecked == true;
        LightGlobalPanel.Visibility = area ? Visibility.Collapsed : Visibility.Visible;
        LightAreaPanel.Visibility = area ? Visibility.Visible : Visibility.Collapsed;
        if (!area) return;

        var keyboard = AreaKeyboardTab.IsChecked == true;
        AreaKeyboardPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        AreaLogoPanel.Visibility = !keyboard && _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;
        LogoUnavailablePanel.Visibility = !keyboard && !_light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;

        var isStatic = KbStaticTab.IsChecked == true;
        KbStaticPanel.Visibility = isStatic ? Visibility.Visible : Visibility.Collapsed;
        KbDynamicPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;
        KbSpeedPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateEffectControlStates()
    {
        var available = _light.Available;
        var sync = _light.SyncEnabled;
        var screenSync = sync && SyncScreenTab.IsChecked == true;
        var soundSync = sync && SyncSoundTab.IsChecked == true;
        var logoOwnedBySync = sync &&
            LightingSync.NormalizeTarget(SettingsManager.Get("KbSyncTarget", LightingSync.TargetBoth)) ==
            LightingSync.TargetBoth;

        var gName = SelectedEffectName(GlobalEffectBox, _light.EffectChoices);
        var gStatic = string.Equals(gName, "Static", StringComparison.OrdinalIgnoreCase);
        GlobalColourButton.IsEnabled = available && gStatic && !screenSync;
        GlobalColourReason.Text = gStatic ? "" : Loc.F("{0} cycles its own palette", Loc.T(gName));
        GlobalSpeedRow.Opacity = gStatic ? 0.35 : 1.0;
        GlobalSpeedSlider.IsEnabled = available && !gStatic && (!sync || soundSync) && KeyboardLighting.EffectsWritable;
        GlobalSpeedText.Text = gStatic ? Loc.T("not used by Static") : $"{GlobalSpeedSlider.Value:0}";

        var lName = SelectedEffectName(LogoEffectBox, LightingSection.LogoEffects);
        var lStatic = string.Equals(lName, "Static", StringComparison.OrdinalIgnoreCase);
        LogoColourButton.IsEnabled = available && lStatic && !logoOwnedBySync;
        LogoColourReason.Text = lStatic ? "" : Loc.F("{0} cycles its own colours", Loc.T(lName));
        LogoSpeedRow.Opacity = lStatic ? 0.35 : 1.0;
        LogoSpeedSlider.IsEnabled = available && !lStatic && !logoOwnedBySync;
    }

    /// <summary>Mirrors Compact: screen sync owns zones/effects/colour/speed; brightness stays as the cap.</summary>
    private void UpdateLightingInteractivity()
    {
        var available = _light.Available;
        var sync = _light.SyncEnabled;
        var screenSync = sync && SyncScreenTab.IsChecked == true;
        var logoOwnedBySync = sync &&
            LightingSync.NormalizeTarget(SettingsManager.Get("KbSyncTarget", LightingSync.TargetBoth)) ==
            LightingSync.TargetBoth;

        // A WMI BIOS that takes zone colours only has no byte for effect/brightness/speed.
        GlobalEffectBox.IsEnabled = available && !screenSync && KeyboardLighting.EffectsWritable;
        GlobalEffectBox.ToolTip = KeyboardLighting.EffectsWritable ? null : Loc.T("This model's lighting takes zone colours only.");
        KbEffectBox.IsEnabled = available && !screenSync && KeyboardLighting.EffectsWritable;
        KbEffectBox.ToolTip = KeyboardLighting.EffectsWritable ? null : Loc.T("This model's lighting takes zone colours only.");
        KbStaticTab.IsEnabled = available && !screenSync;
        KbDynamicTab.IsEnabled = available && !screenSync;
        KbSpeedSlider.IsEnabled = available && KbDynamicTab.IsChecked == true && !screenSync && KeyboardLighting.EffectsWritable;

        var zonesEnabled = available && KbStaticTab.IsChecked == true && !screenSync;
        Zone1Btn.IsEnabled = Zone2Btn.IsEnabled = Zone3Btn.IsEnabled = Zone4Btn.IsEnabled = zonesEnabled;
        ZoneAllBtn.IsEnabled = zonesEnabled;

        LogoEffectBox.IsEnabled = available && _light.LogoAvailable && !logoOwnedBySync;
        LogoBrightnessSlider.IsEnabled = available && _light.LogoAvailable && !logoOwnedBySync;

        // Brightness is the sync cap (stays editable while sync runs), but not writable on
        // zone-colours-only models - mirror Compact.
        GlobalBrightnessSlider.IsEnabled = available && KeyboardLighting.EffectsWritable;
        KbBrightnessSlider.IsEnabled = available && KeyboardLighting.EffectsWritable;

        UpdateEffectControlStates();
    }

    private bool IsZonePicking =>
        LightAreaTab.IsChecked == true && AreaKeyboardTab.IsChecked == true && KbStaticTab.IsChecked == true &&
        _light.Zoned && !_light.SyncEnabled;

    private void RefreshLightingPreview()
    {
        if (KeyboardPreview is null) return;

        var zoned = new List<Color>();
        foreach (var zone in _light.Zones)
            zoned.Add(Color.FromRgb(zone.R, zone.G, zone.B));

        var picking = IsZonePicking;
        KeyboardPreview.IsZonePickingEnabled = picking;
        KeyboardPreview.SelectedZoneIndex = picking && _selectedZone is >= 0 and <= 3 ? _selectedZone : -1;
        LightZoneTip.Text = picking ? Loc.T("Click a zone on the keyboard to pick it") : "";

        var isSync = SyncScreenTab.IsChecked == true || SyncSoundTab.IsChecked == true;
        var isScreen = SyncScreenTab.IsChecked == true;

        Color lidCol;
        double lidLevel;
        double kbBright;
        string summary;
        System.Windows.Media.Brush swatchBrush;

        if (isSync)
        {
            var neutral = Color.FromRgb(0x8A, 0x90, 0xA2);
            KeyboardPreview.ZoneColors = new[] { neutral, neutral, neutral, neutral };
            KeyboardPreview.EffectName = "Static";
            KeyboardPreview.Brightness = 0.55;
            KeyboardPreview.Speed = 4;
            lidCol = LogoColour(_logoColour);
            lidLevel = 0.55;
            kbBright = 55;
            summary = isScreen ? Loc.T("Screen sync") : Loc.T("Sound sync");
            swatchBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE));
            LightOffOverlay.Visibility = Visibility.Collapsed;
        }
        else if (LightGlobalTab.IsChecked == true)
        {
            var colour = LogoColour(_globalColour);
            var effectName = SelectedEffectName(GlobalEffectBox, _light.EffectChoices);
            kbBright = GlobalBrightnessSlider.Value;
            KeyboardPreview.ZoneColors = new[] { colour, colour, colour, colour };
            KeyboardPreview.EffectName = effectName;
            KeyboardPreview.Brightness = Math.Clamp(kbBright / 100, 0, 1);
            KeyboardPreview.Speed = LightingSection.KeyboardSpeedFor((int)Math.Round(GlobalSpeedSlider.Value));
            lidCol = colour;
            lidLevel = Math.Clamp(kbBright / 100, 0, 1);

            var isStatic = string.Equals(effectName, "Static", StringComparison.OrdinalIgnoreCase);
            summary = $"{Loc.T("Global")} · {Loc.T(effectName)}"
                      + (isStatic ? $" · {_globalColour.ToHex()}" : "")
                      + $" · {kbBright:0}%" + (kbBright <= 0.5 ? $" ({Loc.T("off")})" : "");
            swatchBrush = isStatic
                ? new SolidColorBrush(colour)
                : new LinearGradientBrush(Color.FromRgb(0xF4, 0x3F, 0x5E), Color.FromRgb(0x22, 0xD3, 0xEE), 0);
            LightOffOverlay.Visibility = kbBright <= 0.5 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            var animated = KbDynamicTab.IsChecked == true;
            var effectName = animated ? SelectedEffectName(KbEffectBox, _light.DynamicEffects) : "Static";
            kbBright = KbBrightnessSlider.Value;
            KeyboardPreview.ZoneColors = zoned;
            KeyboardPreview.EffectName = effectName;
            KeyboardPreview.Brightness = Math.Clamp(kbBright / 100, 0, 1);
            KeyboardPreview.Speed = (int)Math.Round(KbSpeedSlider.Value);
            lidCol = LogoColour(_logoColour);
            lidLevel = Math.Clamp(LogoBrightnessSlider.Value / 100, 0, 1);

            summary = $"{Loc.T("Area")} · {(animated ? Loc.T(effectName) : Loc.T("Static zones"))} · {kbBright:0}%"
                      + (kbBright <= 0.5 ? $" ({Loc.T("off")})" : "");
            var grad = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 0) };
            for (var i = 0; i < zoned.Count; i++)
                grad.GradientStops.Add(new GradientStop(zoned[i], zoned.Count == 1 ? 0 : (double)i / (zoned.Count - 1)));
            swatchBrush = grad;
            LightOffOverlay.Visibility = kbBright <= 0.5 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Update lid badge directly under the keyboard
        if (lidLevel > 0.01)
        {
            LidBadgeBorder.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(lidLevel * 220, 20, 255), lidCol.R, lidCol.G, lidCol.B));
            LidBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(lidLevel * 255, 60, 255), lidCol.R, lidCol.G, lidCol.B));
            // Foreground follows the badge colour's luminance, not brightness: on Light a bright
            // lid colour would otherwise get dark-theme assumptions and read dark-on-dark.
            LidBadgeText.Foreground = new SolidColorBrush(ThemePalette.ReadableForeground(lidCol));
        }
        else
        {
            LidBadgeBorder.SetResourceReference(Border.BackgroundProperty, "DesktopBgBrush");
            LidBadgeBorder.SetResourceReference(Border.BorderBrushProperty, "DesktopLine2Brush");
            LidBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        }

        LightNowSummaryText.Text = summary;
        LightNowSwatch.Background = swatchBrush;
        LightNowSwatch.Opacity = kbBright > 0.5 || isSync ? 1.0 : 0.3;

        PaintZoneChips();
        PaintZoneLabels();
    }

    private static Color LogoColour(KeyboardColor colour) => Color.FromRgb(colour.R, colour.G, colour.B);

    private void PaintColourButtons()
    {
        var global = new SolidColorBrush(ThemePalette.ReadableLabel(LogoColour(_globalColour), ThemeManager.IsLight));
        GlobalColourButton.Content = _globalColour.ToHex();
        GlobalColourButton.Foreground = global;
        GlobalColourButton.BorderBrush = global;

        var logo = new SolidColorBrush(ThemePalette.ReadableLabel(LogoColour(_logoColour), ThemeManager.IsLight));
        LogoColourButton.Content = _logoColour.ToHex();
        LogoColourButton.Foreground = logo;
        LogoColourButton.BorderBrush = logo;
    }

    private void PaintZoneChips()
    {
        var buttons = new[] { Zone1Btn, Zone2Btn, Zone3Btn, Zone4Btn };
        var swatches = new[] { Zone1Swatch, Zone2Swatch, Zone3Swatch, Zone4Swatch };
        for (var i = 0; i < buttons.Length; i++)
        {
            var zone = _light.Zone(i);
            swatches[i].Background = new SolidColorBrush(Color.FromRgb(zone.R, zone.G, zone.B));
            buttons[i].SetResourceReference(Button.BorderBrushProperty, _selectedZone == i ? "AccentBrush" : "DesktopLine2Brush");
        }

        var grad = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 0) };
        for (var i = 0; i < 4; i++)
        {
            var z = _light.Zone(i);
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(z.R, z.G, z.B), i / 3.0));
        }
        ZoneAllSwatch.Background = grad;
        ZoneAllBtn.SetResourceReference(Button.BorderBrushProperty, _selectedZone == 9 ? "AccentBrush" : "DesktopLine2Brush");
    }

    private void PaintZoneLabels()
    {
        var labels = new[] { ZoneLabel1, ZoneLabel2, ZoneLabel3, ZoneLabel4 };
        var picking = IsZonePicking;

        for (var i = 0; i < labels.Length; i++)
        {
            var active = picking && (_selectedZone == 9 || _selectedZone == i);
            labels[i].SetResourceReference(Button.BorderBrushProperty, active ? "AccentBrush" : "DesktopLineBrush");
            labels[i].SetResourceReference(TextBlock.ForegroundProperty, active ? "TextPrimaryBrush" : "TextDimBrush");
        }
    }

    private void KeyboardPreview_ZoneClicked(int zone)
    {
        if (_lightLoading) return;
        if (!IsZonePicking) return;
        _selectedZone = zone;
        RefreshLightingPreview();
    }

    private void ZoneLabel_Click(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        if (!IsZonePicking || sender is not Button { Tag: string tag }) return;
        _selectedZone = int.Parse(tag);
        RefreshLightingPreview();
    }

    private void LightTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        UpdateEffectControlStates();
        RefreshLightingPreview();
        var isGlobal = LightGlobalTab.IsChecked == true;
        UiTransitions.SlideX(isGlobal ? LightGlobalPanel : LightAreaPanel, isGlobal ? -12 : 12, 140);

        if (!_light.Available) return;
        if (_light.SyncEnabled)
        {
            SettingsManager.Save("KbLightingSource", isGlobal ? "Global" : "Area");
            return;
        }

        if (isGlobal) ApplyGlobal();
        else
        {
            ApplyCurrentKeyboard();
            ApplyLogo();
        }
    }

    private void LightDevice_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        RefreshLightingPreview();
        var isKeyboard = AreaKeyboardTab.IsChecked == true;
        UiTransitions.SlideX(isKeyboard ? AreaKeyboardPanel : _light.LogoAvailable ? AreaLogoPanel : LogoUnavailablePanel, isKeyboard ? -12 : 12, 140);
    }

    private void KbMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        UpdateLightingInteractivity();
        RefreshLightingPreview();

        var isStatic = KbStaticTab.IsChecked == true;
        UiTransitions.SlideX(isStatic ? KbStaticPanel : KbDynamicPanel, isStatic ? -12 : 12, 140);
        SettingsManager.Save("KbStyle", isStatic ? "Static" : "Dynamic");

        if (!_light.Available || _light.SyncEnabled) return;
        ApplyCurrentKeyboard();
    }

    private void Zone_Click(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        if (!_light.Available || sender is not Button { Tag: string tag }) return;

        var target = int.Parse(tag);
        _selectedZone = target;
        var all = target == 9;

        var current = _light.Zone(all ? 0 : target);
        if (PickColour(Color.FromRgb(current.R, current.G, current.B)) is not { } chosen)
        {
            RefreshLightingPreview();
            return;
        }

        var colour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        var brightness = (int)Math.Round(KbBrightnessSlider.Value);

        if (_light.SyncEnabled)
        {
            if (all)
                for (var i = 0; i < 4; i++) _light.PersistZone(i, colour);
            else
                _light.PersistZone(target, colour);
        }
        else if (all)
            _light.SetAllZones(colour, brightness);
        else
            _light.SetZone(target, colour, brightness);

        RefreshLightingPreview();
        ShowLightingStatus();
    }

    private void KbEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        RefreshLightingPreview();
        ApplyCurrentKeyboard();
    }

    private void KbBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        KbBrightnessText.Text = FormatBrightness(e.NewValue);
        RefreshLightingPreview();
        ApplyCurrentKeyboard();
    }

    private void KbSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        KbSpeedText.Text = $"{e.NewValue:0}";
        RefreshLightingPreview();
        if (KbDynamicTab.IsChecked == true) ApplyCurrentKeyboard();
    }

    private void ApplyCurrentKeyboard()
    {
        if (!_light.Available) return;

        var brightness = (int)Math.Round(KbBrightnessSlider.Value);
        var speed = (int)Math.Round(KbSpeedSlider.Value);
        SettingsManager.Save("KbBrightness", brightness);

        if (_light.SyncEnabled)
        {
            // Sync owns the LEDs; the tray reads KbBrightness/KbSpeed/KbEffect live as its cap/effect.
            if (KbStaticTab.IsChecked == true)
                SettingsManager.Save("KbLightingSource", "Area");
            else
            {
                SettingsManager.Save("KbSpeed", speed);
                _light.SaveEffectSettings(SelectedEffect(KbEffectBox, _light.DynamicEffects));
            }
            return;
        }

        if (KbStaticTab.IsChecked == true)
        {
            _light.ApplyZones(brightness);
        }
        else
        {
            SettingsManager.Save("KbSpeed", speed);
            _light.ApplyEffect(SelectedEffect(KbEffectBox, _light.DynamicEffects), brightness, speed);
        }

        ShowLightingStatus();
    }

    private static int EffectIndex(
        IReadOnlyList<(string Name, KeyboardEffect Effect)> table, string? name)
    {
        // Saved names may be display names or the older enum names (Shifting/Meteor/Twinkling).
        var wanted = AcerKeyboard.ParseEffect(name);
        for (var i = 0; i < table.Count; i++)
            if (table[i].Effect == wanted) return i;
        return 0;
    }

    private static string SelectedEffectName(
        ComboBox box, IReadOnlyList<(string Name, KeyboardEffect Effect)> table) =>
        box.SelectedIndex >= 0 && box.SelectedIndex < table.Count ? table[box.SelectedIndex].Name : "Static";

    private static KeyboardEffect SelectedEffect(
        ComboBox box, IReadOnlyList<(string Name, KeyboardEffect Effect)> table) =>
        box.SelectedIndex >= 0 && box.SelectedIndex < table.Count ? table[box.SelectedIndex].Effect : KeyboardEffect.Static;

    private void ShowLightingStatus()
    {
        LightingStatusText.Text = _light.Status;
        LightingStatusText.Visibility = string.IsNullOrWhiteSpace(_light.Status)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void GlobalEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateEffectControlStates();
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalColour_Click(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        if (PickColour(Color.FromRgb(_globalColour.R, _globalColour.G, _globalColour.B)) is not { } chosen) return;
        _globalColour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        PaintColourButtons();
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        GlobalBrightnessText.Text = FormatBrightness(e.NewValue);
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        GlobalSpeedText.Text = $"{e.NewValue:0}";
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void ApplyGlobal()
    {
        if (!_light.Available) return;
        var effect = SelectedEffect(GlobalEffectBox, _light.EffectChoices);
        var brightness = (int)Math.Round(GlobalBrightnessSlider.Value);
        var step = (int)Math.Round(GlobalSpeedSlider.Value);
        if (_light.SyncEnabled)
        {
            _light.SaveGlobalSettings(effect, _globalColour, brightness, step);
            return;
        }
        _light.ApplyGlobal(effect, _globalColour, brightness, step);
        ShowLightingStatus();
    }

    private void LogoEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateEffectControlStates();
        ApplyLogo();
    }

    private void LogoColour_Click(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        if (PickColour(Color.FromRgb(_logoColour.R, _logoColour.G, _logoColour.B)) is not { } chosen) return;
        _logoColour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        PaintColourButtons();
        ApplyLogo();
    }

    private void LogoBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        LogoBrightnessText.Text = FormatBrightness(e.NewValue);
        ApplyLogo();
    }

    private void LogoSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        LogoSpeedText.Text = $"{e.NewValue:0}";
        ApplyLogo();
    }

    private void ApplyLogo()
    {
        if (!_light.Available || !_light.LogoAvailable) return;
        var effect = LightingSection.LogoEffects[Math.Max(0, LogoEffectBox.SelectedIndex)].Effect;
        if (_light.SyncEnabled)
        {
            _light.SaveLogoSettings(effect, _logoColour,
                (int)Math.Round(LogoBrightnessSlider.Value),
                (int)Math.Round(LogoSpeedSlider.Value));
            KeyboardPreview.LidColor = LogoColour(_logoColour);
            KeyboardPreview.LidBrightness = Math.Clamp(LogoBrightnessSlider.Value / 100, 0, 1);
            RefreshLightingPreview();
            return;
        }
        _light.ApplyLogo(effect, _logoColour,
            (int)Math.Round(LogoBrightnessSlider.Value),
            (int)Math.Round(LogoSpeedSlider.Value));
        KeyboardPreview.LidColor = LogoColour(_logoColour);
        KeyboardPreview.LidBrightness = Math.Clamp(LogoBrightnessSlider.Value / 100, 0, 1);
        RefreshLightingPreview();
        ShowLightingStatus();
    }

    private void SetSyncSource(string source, bool on)
    {
        SettingsManager.Save("KbSyncEnabled", on ? 1 : 0);

        if (on)
        {
            SettingsManager.Save("KbSyncSource", source);
            var global = LightGlobalTab.IsChecked == true;
            SettingsManager.Save("KbLightingSource", global ? "Global" : "Area");

            _lightLoading = true;
            try
            {
                if (global && GlobalBrightnessSlider.Value < 1)
                {
                    GlobalBrightnessSlider.Value = 100;
                    GlobalBrightnessText.Text = FormatBrightness(100);
                    SettingsManager.Save("KbGlobal_Brightness", 100);
                }
                else if (!global && KbBrightnessSlider.Value < 1)
                {
                    KbBrightnessSlider.Value = 100;
                    KbBrightnessText.Text = FormatBrightness(100);
                    SettingsManager.Save("KbBrightness", 100);
                }
            }
            finally
            {
                _lightLoading = false;
            }
        }

        UpdateSyncPanels();
    }

    private void SyncSource_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        var screen = SyncScreenTab.IsChecked == true;
        var sound = SyncSoundTab.IsChecked == true;
        SetSyncSource(sound ? LightingSync.SourceSound : LightingSync.SourceScreen, screen || sound);
        RefreshLightingPreview();
    }

    private void ScreenPulse_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        _light.SetScreenPulse(TogScreenPulse.IsChecked == true);
        UpdateSyncPanels();
    }

    private void UpdateSyncPanels()
    {
        var screen = SyncScreenTab.IsChecked == true;
        var sound = SyncSoundTab.IsChecked == true;
        var pulse = TogScreenPulse.IsChecked == true;
        SyncOffNote.Visibility = !screen && !sound ? Visibility.Visible : Visibility.Collapsed;
        SyncTargetRow.Visibility = (screen || sound) && _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;
        SaturationPanel.Visibility = screen ? Visibility.Visible : Visibility.Collapsed;
        ScreenPulsePanel.Visibility = screen ? Visibility.Visible : Visibility.Collapsed;
        FloorPanel.Visibility = screen && pulse ? Visibility.Visible : Visibility.Collapsed;
        SensitivityPanel.Visibility = sound || (screen && pulse) ? Visibility.Visible : Visibility.Collapsed;
        SoundPanel.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        UpdateLightingInteractivity();
    }

    private void UpdateLogoPanels()
    {
        if (LidBadgePanel is not null)
            LidBadgePanel.Visibility = _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;
        LogoRecheckBtn.Visibility = KeyboardLighting.HasLidDevice ? Visibility.Visible : Visibility.Collapsed;
        LogoRecheckBtn.Content = Loc.X(SettingsManager.Get("KbLogoAvailable", -1) < 0 ? "S0623" : "S0404");
        if (LightAreaTab.IsChecked == true && AreaLogoTab.IsChecked == true)
        {
            AreaLogoPanel.Visibility = _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;
            LogoUnavailablePanel.Visibility = _light.LogoAvailable ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void SoundMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading || SoundModeBox.SelectedIndex < 0) return;
        SettingsManager.Save("KbSoundMode", SoundModeBox.SelectedIndex switch
        {
            0 => LightingSync.SoundModePeak,
            2 => LightingSync.SoundModeBeat,
            3 => LightingSync.SoundModeVibe,
            _ => LightingSync.SoundModeSpectrum
        });
    }

    private void SyncTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading || SyncTargetBox.SelectedIndex < 0) return;
        SettingsManager.Save("KbSyncTarget", SyncTargetBox.SelectedIndex == 0
            ? LightingSync.TargetKeyboard
            : LightingSync.TargetBoth);
        UpdateLightingInteractivity();
    }

    private const int LogoCheckRevision = 2;

    private void LogoCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        if (!_light.Available || !KeyboardLighting.HasLidDevice) return;
        AcerKeyboard.SetEffect(
            KeyboardEffect.Static, 100, 0, leftwards: false,
            new KeyboardColor(0, 255, 0), AcerKeyboard.LidDevice);

        var answer = MessageBox.Show(
            Loc.T("Did the 'N' logo on the lid change to green (or another colour that is not the power mode's colour)?\n\nThe power mode colours the logo white, orange, red or violet. If it stayed on the power mode's colour, choose No."),
            Loc.T("Lid logo"),
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.Cancel) return;
        SettingsManager.Save("KbLogoAvailable", answer == MessageBoxResult.Yes ? 1 : 0);
        SettingsManager.Save("KbLogoCheckRevision", LogoCheckRevision);
        _light.Load();
        UpdateLogoPanels();
        if (_light.LogoAvailable) ApplyLogo();
    }

    private void Saturation_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        SaturationText.Text = $"{e.NewValue:0}%";
        _light.SetSaturation((int)Math.Round(e.NewValue));
    }

    private void Floor_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        FloorText.Text = $"{e.NewValue:0}%";
        _light.SetSyncFloor((int)Math.Round(e.NewValue));
    }

    private void Sensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        SensitivityText.Text = $"{e.NewValue:0}";
        _light.SetSensitivity((int)Math.Round(e.NewValue));
    }

    private void Blink_Changed(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        _light.SetBlinkOnMode(TogBlinkOnMode.IsChecked == true);
    }

    private static Color? PickColour(Color current)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(255, current.R, current.G, current.B)
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
        var chosen = dialog.Color;
        return Color.FromRgb(chosen.R, chosen.G, chosen.B);
    }
}
