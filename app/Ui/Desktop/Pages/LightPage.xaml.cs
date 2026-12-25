using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Nitrous.Ui.Desktop.Pages;

/// <summary>The LIGHT page: the same lighting state and writes the compact card uses.</summary>
public sealed partial class LightPage : UserControl
{
    private readonly LightingSection _light = new();
    private bool _lightLoading = true;
    private bool _shown;
    private string? _pendingPreset;
    private KeyboardColor _globalColour = KeyboardColor.FromHex("#B388FF");
    private KeyboardColor _logoColour = KeyboardColor.FromHex("#B388FF");

    public LightPage()
    {
        InitializeComponent();

        // The sound styles the tray's sync uses, and which device the sync drives. Both are
        // settings the tray reads; the page only offers them.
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

    /// <summary>Opens the Area preset, for the capture path.</summary>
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

    /// <summary>Turns screen sync on, for the capture path.</summary>
    internal void EnableScreenSync()
    {
        if (!_shown)
        {
            _pendingPreset = "sync";
            return;
        }

        TogScreenSync.IsChecked = true;
    }

    /// <summary>Loads the saved lighting state and paints the page. Also resumes the preview clock.</summary>
    internal void OnShown()
    {
        KeyboardPreview.IsActive = true;
        _light.Load();

        _lightLoading = true;
        try
        {
            LightStatusTag.Text = _light.Available ? Loc.T("Controller ready") : Loc.T("No controller");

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

            // The change handlers are guarded during load, so the labels are written here.
            GlobalBrightnessText.Text = $"{GlobalBrightnessSlider.Value:0}%";
            GlobalSpeedText.Text = $"{GlobalSpeedSlider.Value:0}";
            KbBrightnessText.Text = $"{KbBrightnessSlider.Value:0}%";
            KbSpeedText.Text = $"{KbSpeedSlider.Value:0}";
            LogoBrightnessText.Text = $"{LogoBrightnessSlider.Value:0}%";
            LogoSpeedText.Text = $"{LogoSpeedSlider.Value:0}";
            SaturationText.Text = $"{SaturationSlider.Value:0}%";
            FloorText.Text = $"{FloorSlider.Value:0}%";
            SensitivityText.Text = $"{SensitivitySlider.Value:0}";

            TogScreenSync.IsChecked = _light.SyncEnabled && _light.SyncSource != LightingSync.SourceSound;
            TogSoundSync.IsChecked = _light.SyncEnabled && _light.SyncSource == LightingSync.SourceSound;
            TogBlinkOnMode.IsChecked = _light.BlinkOnMode;
            TogScreenPulse.IsChecked = _light.ScreenPulse;
            if (_pendingPreset == "sync") TogScreenSync.IsChecked = true;

            // Open on the preset that is actually on the keyboard: the last applied source. A page
            // that always opens on Global shows an unlit preview while an Area preset is running.
            var appliedSource = SettingsManager.Get("KbLightingSource", "Global");
            var areaApplied = string.Equals(appliedSource, "Area", StringComparison.OrdinalIgnoreCase);
            LightGlobalTab.IsChecked = !areaApplied;
            LightAreaTab.IsChecked = areaApplied;

            // A capture names the preset it wants before the page has loaded; that wins. Nothing is
            // written while loading, so taking a screenshot never changes the keyboard.
            if (_pendingPreset is "area" or "logo")
            {
                LightGlobalTab.IsChecked = false;
                LightAreaTab.IsChecked = true;
                if (_pendingPreset == "logo") AreaLogoTab.IsChecked = true;
            }

            // Static and Dynamic are saved: the next launch re-applies that choice.
            var style = SettingsManager.Get("KbStyle", "Static");
            KbStaticTab.IsChecked = style != "Dynamic";
            KbDynamicTab.IsChecked = style == "Dynamic";

            // A single-colour keyboard has one zone; the pickers would be a lie.
            var zonedVisibility = _light.Zoned ? Visibility.Visible : Visibility.Collapsed;
            Zone2Btn.Visibility = zonedVisibility;
            Zone3Btn.Visibility = zonedVisibility;
            Zone4Btn.Visibility = zonedVisibility;
            ZoneHint.Text = _light.Zoned
                ? Loc.T("This keyboard reports four zones, so each takes its own colour.")
                : Loc.T("This keyboard has a single colour, so one colour applies to the whole keyboard.");

            // The lid panel is replaced by a notice where the model has no addressable logo.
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
            RefreshLightingPreview();
            PaintColourButtons();
        }
        finally
        {
            _lightLoading = false;
        }

        _shown = true;
        _pendingPreset = null;
    }

    internal void OnHidden()
    {
        KeyboardPreview.IsActive = false;
    }

    private void UpdateLightingPanels()
    {
        var area = LightAreaTab.IsChecked == true;
        LightGlobalPanel.Visibility = area ? Visibility.Collapsed : Visibility.Visible;
        LightAreaPanel.Visibility = area ? Visibility.Visible : Visibility.Collapsed;
        if (!area) return;

        var keyboard = AreaKeyboardTab.IsChecked == true;
        AreaKeyboardPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        AreaLogoPanel.Visibility = !keyboard && _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;

        var isStatic = KbStaticTab.IsChecked == true;
        KbStaticPanel.Visibility = isStatic ? Visibility.Visible : Visibility.Collapsed;
        KbDynamicPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;
        KbSpeedPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshLightingPreview()
    {
        if (KeyboardPreview is null) return;

        var zoned = new List<Color>();
        foreach (var zone in _light.Zones)
            zoned.Add(Color.FromRgb(zone.R, zone.G, zone.B));

        // With a sync running the LEDs are driven by the screen or the audio, not by a preset, and
        // that content cannot be read from here. Show a neutral board and name the source rather
        // than animating a preset that is not on the keyboard.
        if (_light.SyncEnabled)
        {
            var neutral = Color.FromRgb(0x8A, 0x90, 0xA2);
            KeyboardPreview.ZoneColors = new[] { neutral, neutral, neutral, neutral };
            KeyboardPreview.EffectName = "Static";
            KeyboardPreview.Brightness = 0.55;
            KeyboardPreview.Speed = 4;
            KeyboardPreview.LidColor = LogoColour(_logoColour);
            KeyboardPreview.LidBrightness = 0.55;

            LightEffectTag.Text = _light.SyncSource == LightingSync.SourceSound ? Loc.T("Sound sync") : Loc.T("Screen sync");
            LightBrightnessTag.Text = Loc.T("sync");

            PaintZoneChips();
            return;
        }

        if (LightGlobalTab.IsChecked == true)
        {
            // Global is one effect over one colour for both devices, so the preview shows exactly
            // that rather than the Area zones.
            var colour = LogoColour(_globalColour);
            KeyboardPreview.ZoneColors = new[] { colour, colour, colour, colour };
            KeyboardPreview.EffectName = SelectedEffectName(GlobalEffectBox, _light.EffectChoices);
            KeyboardPreview.Brightness = Math.Clamp(GlobalBrightnessSlider.Value / 100, 0, 1);
            KeyboardPreview.Speed = LightingSection.KeyboardSpeedFor((int)Math.Round(GlobalSpeedSlider.Value));
            KeyboardPreview.LidColor = colour;

            // Global drives both devices with the one level, as the firmware write does.
            KeyboardPreview.LidBrightness = Math.Clamp(GlobalBrightnessSlider.Value / 100, 0, 1);

            LightEffectTag.Text = Loc.T(KeyboardPreview.EffectName);
            LightBrightnessTag.Text = $"{GlobalBrightnessSlider.Value:0}%";
        }
        else
        {
            var keyboard = AreaKeyboardTab.IsChecked == true;
            var animated = keyboard && KbDynamicTab.IsChecked == true;

            KeyboardPreview.ZoneColors = zoned;
            KeyboardPreview.EffectName = animated ? SelectedEffectName(KbEffectBox, _light.DynamicEffects) : "Static";
            KeyboardPreview.Brightness = Math.Clamp(KbBrightnessSlider.Value / 100, 0, 1);
            KeyboardPreview.Speed = (int)Math.Round(KbSpeedSlider.Value);
            KeyboardPreview.LidColor = LogoColour(_logoColour);
            KeyboardPreview.LidBrightness = Math.Clamp(LogoBrightnessSlider.Value / 100, 0, 1);

            LightEffectTag.Text = Loc.T(KeyboardPreview.EffectName);
            LightBrightnessTag.Text = $"{KbBrightnessSlider.Value:0}%";
        }

        PaintZoneChips();
    }

    private static Color LogoColour(KeyboardColor colour) => Color.FromRgb(colour.R, colour.G, colour.B);

    private void PaintColourButtons()
    {
        var global = new SolidColorBrush(LogoColour(_globalColour));
        GlobalColourButton.Content = _globalColour.ToHex();
        GlobalColourButton.Foreground = global;
        GlobalColourButton.BorderBrush = global;

        var logo = new SolidColorBrush(LogoColour(_logoColour));
        LogoColourButton.Content = _logoColour.ToHex();
        LogoColourButton.Foreground = logo;
        LogoColourButton.BorderBrush = logo;
    }

    private void PaintZoneChips()
    {
        var buttons = new[] { Zone1Btn, Zone2Btn, Zone3Btn, Zone4Btn };
        for (var i = 0; i < buttons.Length; i++)
        {
            var zone = _light.Zone(i);
            buttons[i].BorderBrush = new SolidColorBrush(Color.FromRgb(zone.R, zone.G, zone.B));
            buttons[i].Background = new SolidColorBrush(Color.FromArgb(40, zone.R, zone.G, zone.B));
        }
    }

    private void LightTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        RefreshLightingPreview();
        var isGlobal = LightGlobalTab.IsChecked == true;
        UiTransitions.SlideX(isGlobal ? LightGlobalPanel : LightAreaPanel, isGlobal ? -12 : 12, 140);

        // Choosing a tab applies that preset. While a sync owns the LEDs, switching only records
        // which preset returns when the sync is turned off - applying now would be overwritten.
        if (!_light.Available) return;

        if (_light.SyncEnabled)
        {
            SettingsManager.Save("KbLightingSource", LightGlobalTab.IsChecked == true ? "Global" : "Area");
            return;
        }

        if (LightGlobalTab.IsChecked == true)
        {
            ApplyGlobal();
        }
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
        var isKeyboard = AreaKeyboardTab.IsChecked == true;
        UiTransitions.SlideX(isKeyboard ? AreaKeyboardPanel : AreaLogoPanel, isKeyboard ? -12 : 12, 140);
    }

    private void KbMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        RefreshLightingPreview();

        var isStatic = KbStaticTab.IsChecked == true;
        UiTransitions.SlideX(isStatic ? KbStaticPanel : KbDynamicPanel, isStatic ? -12 : 12, 140);

        // Saved, because the next launch re-applies the lighting from this choice; without it a
        // Dynamic effect would come back as the Static zone colours.
        SettingsManager.Save("KbStyle", isStatic ? "Static" : "Dynamic");

        if (!_light.Available || _light.SyncEnabled) return;
        ApplyCurrentKeyboard();
    }

    private void Zone_Click(object sender, RoutedEventArgs e)
    {
        if (!_light.Available || sender is not Button { Tag: string tag }) return;

        var all = tag == "9";

        // The picker opens on the colour the target already has, so a cancel changes nothing.
        var current = _light.Zone(all ? 0 : int.Parse(tag));
        if (PickColour(Color.FromRgb(current.R, current.G, current.B)) is not { } chosen) return;

        var colour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        var brightness = (int)Math.Round(KbBrightnessSlider.Value);

        if (all)
        {
            // One pass over the four zones; setting zone 0 first would be a wasted write.
            for (var i = 0; i < 4; i++) _light.SetZone(i, colour, brightness);
        }
        else
        {
            _light.SetZone(int.Parse(tag), colour, brightness);
        }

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
        KbBrightnessText.Text = $"{e.NewValue:0}%";
        RefreshLightingPreview();
        ApplyCurrentKeyboard();
    }

    private void KbSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;

        KbSpeedText.Text = $"{e.NewValue:0}";
        RefreshLightingPreview();

        // Speed is part of a dynamic effect's write; Static has no speed to send.
        if (KbDynamicTab.IsChecked == true) ApplyCurrentKeyboard();
    }

    /// <summary>Static writes the zone colours; Dynamic writes the chosen effect over them.</summary>
    private void ApplyCurrentKeyboard()
    {
        if (!_light.Available) return;

        var brightness = (int)Math.Round(KbBrightnessSlider.Value);
        var speed = (int)Math.Round(KbSpeedSlider.Value);

        SettingsManager.Save("KbBrightness", brightness);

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
        for (var i = 0; i < table.Count; i++)
        {
            if (table[i].Name == name) return i;
        }

        return 0;
    }

    private static string SelectedEffectName(
        ComboBox box, IReadOnlyList<(string Name, KeyboardEffect Effect)> table) =>
        box.SelectedIndex >= 0 && box.SelectedIndex < table.Count
            ? table[box.SelectedIndex].Name
            : "Static";

    private static KeyboardEffect SelectedEffect(
        ComboBox box, IReadOnlyList<(string Name, KeyboardEffect Effect)> table) =>
        box.SelectedIndex >= 0 && box.SelectedIndex < table.Count
            ? table[box.SelectedIndex].Effect
            : KeyboardEffect.Static;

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
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalColour_Click(object sender, RoutedEventArgs e)
    {
        if (PickColour(Color.FromRgb(_globalColour.R, _globalColour.G, _globalColour.B)) is not { } chosen) return;

        _globalColour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        PaintColourButtons();
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        GlobalBrightnessText.Text = $"{e.NewValue:0}%";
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
        _light.ApplyGlobal(
            effect,
            _globalColour,
            (int)Math.Round(GlobalBrightnessSlider.Value),
            (int)Math.Round(GlobalSpeedSlider.Value));

        ShowLightingStatus();
    }

    private void LogoEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        ApplyLogo();
    }

    private void LogoColour_Click(object sender, RoutedEventArgs e)
    {
        if (PickColour(Color.FromRgb(_logoColour.R, _logoColour.G, _logoColour.B)) is not { } chosen) return;

        _logoColour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        PaintColourButtons();
        ApplyLogo();
    }

    private void LogoBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        LogoBrightnessText.Text = $"{e.NewValue:0}%";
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
        _light.ApplyLogo(
            effect,
            _logoColour,
            (int)Math.Round(LogoBrightnessSlider.Value),
            (int)Math.Round(LogoSpeedSlider.Value));

        KeyboardPreview.LidColor = LogoColour(_logoColour);
        KeyboardPreview.LidBrightness = Math.Clamp(LogoBrightnessSlider.Value / 100, 0, 1);
        ShowLightingStatus();
    }

    /// <summary>
    /// Screen sync and sound sync are one source, exactly as the compact page treats them: turning
    /// one on turns the other off, records which preset the sync is capping, and lifts a zero
    /// brightness because a sync at 0% looks broken.
    /// </summary>
    private void SetSyncSource(string source, bool on)
    {
        SettingsManager.Save("KbSyncEnabled", on ? 1 : 0);

        if (on)
        {
            SettingsManager.Save("KbSyncSource", source);

            var global = LightGlobalTab.IsChecked == true;
            SettingsManager.Save("KbLightingSource", global ? "Global" : "Area");

            if (global && GlobalBrightnessSlider.Value < 1)
            {
                GlobalBrightnessSlider.Value = 100;
                SettingsManager.Save("KbGlobal_Brightness", 100);
            }
            else if (!global && KbBrightnessSlider.Value < 1)
            {
                KbBrightnessSlider.Value = 100;
                SettingsManager.Save("KbBrightness", 100);
            }
        }

        UpdateSyncPanels();
    }

    /// <summary>Screen sync's own audio pulse; it is not the sound-sync source.</summary>
    private void ScreenPulse_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        _light.SetScreenPulse(TogScreenPulse.IsChecked == true);
    }

    private void Sync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;

        var screen = TogScreenSync.IsChecked == true;

        _lightLoading = true;
        try
        {
            // One switch, one source: the other one cannot stay on.
            TogSoundSync.IsChecked = false;
        }
        finally
        {
            _lightLoading = false;
        }

        SetSyncSource(LightingSync.SourceScreen, screen);
        RefreshLightingPreview();
    }

    private void SoundSync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;

        var sound = TogSoundSync.IsChecked == true;

        _lightLoading = true;
        try
        {
            TogScreenSync.IsChecked = false;
        }
        finally
        {
            _lightLoading = false;
        }

        SetSyncSource(LightingSync.SourceSound, sound);
        RefreshLightingPreview();
    }

    private void UpdateSyncPanels()
    {
        var screen = TogScreenSync.IsChecked == true;
        var sound = TogSoundSync.IsChecked == true;

        SaturationPanel.Visibility = screen ? Visibility.Visible : Visibility.Collapsed;
        SoundPanel.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        SyncTargetRow.Visibility = screen || sound ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The lid panel is replaced by a notice where the model has no addressable logo.</summary>
    private void UpdateLogoPanels()
    {
        AreaLogoPanel.Visibility = _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;
        LogoUnavailablePanel.Visibility = _light.LogoAvailable ? Visibility.Collapsed : Visibility.Visible;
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

    /// <summary>Which devices the sync drives: the keyboard alone, or the lid with it.</summary>
    private void SyncTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading || SyncTargetBox.SelectedIndex < 0) return;

        SettingsManager.Save("KbSyncTarget", SyncTargetBox.SelectedIndex == 0
            ? LightingSync.TargetKeyboard
            : LightingSync.TargetBoth);
    }

    private const int LogoCheckRevision = 2;

    /// <summary>
    /// The one question the protocol cannot answer: does this model have a separately addressable
    /// lid logo? Writes a conspicuous colour to the lid device and asks. The answer is remembered,
    /// exactly as the compact page does it.
    /// </summary>
    private void LogoCheck_Click(object sender, RoutedEventArgs e)
    {
        if (!_light.Available) return;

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

    /// <summary>The system colour picker, in the same place the compact page offers it.</summary>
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
