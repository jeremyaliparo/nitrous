using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nitrous.Helpers;
using Nitrous.Managers;

using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace Nitrous.Ui.Controls;

/// <summary>
/// A focusable recorder for a global hotkey. Click it, press the combination, and the stored
/// "modifiers|virtualKey" string is produced in <see cref="Combo"/>; Escape clears it.
///
/// The rules are the ones the settings page already used: a bare modifier is ignored, at least one
/// modifier is required so a plain letter cannot be bound, and the modifier state is read from the
/// keyboard at the moment the key goes down. Formatting is delegated to
/// <see cref="HotkeyBinding"/>, which stays the single source of truth for the stored format.
/// </summary>
public sealed class HotkeyCaptureBox : Control
{
    static HotkeyCaptureBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(HotkeyCaptureBox),
            new FrameworkPropertyMetadata(typeof(HotkeyCaptureBox)));
    }

    public static readonly DependencyProperty ComboProperty = DependencyProperty.Register(
        nameof(Combo), typeof(string), typeof(HotkeyCaptureBox),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnComboChanged));

    public static readonly DependencyProperty IsListeningProperty = DependencyProperty.Register(
        nameof(IsListening), typeof(bool), typeof(HotkeyCaptureBox),
        new FrameworkPropertyMetadata(false, OnListeningChanged));

    /// <summary>
    /// The registry key this box reads and writes, e.g. Hotkey_CyclePower. When set, the control
    /// persists its own combo and raises <see cref="HotkeyChangeSignal"/> so the tray re-registers.
    /// </summary>
    public static readonly DependencyProperty SettingKeyProperty = DependencyProperty.Register(
        nameof(SettingKey), typeof(string), typeof(HotkeyCaptureBox),
        new FrameworkPropertyMetadata(string.Empty, OnSettingKeyChanged));

    /// <summary>What the box paints: the formatted combo, "Listening…", or "None".</summary>
    public static readonly DependencyProperty DisplayProperty = DependencyProperty.Register(
        nameof(Display), typeof(string), typeof(HotkeyCaptureBox),
        new FrameworkPropertyMetadata("None"));

    public string Combo
    {
        get => (string)GetValue(ComboProperty);
        set => SetValue(ComboProperty, value);
    }

    /// <summary>The registry key this box reads and writes, e.g. <c>Hotkey_CyclePower</c>.</summary>
    public string SettingKey
    {
        get => (string)GetValue(SettingKeyProperty);
        set => SetValue(SettingKeyProperty, value);
    }

    public bool IsListening
    {
        get => (bool)GetValue(IsListeningProperty);
        set => SetValue(IsListeningProperty, value);
    }

    public string Display
    {
        get => (string)GetValue(DisplayProperty);
        private set => SetValue(DisplayProperty, value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        e.Handled = true;
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        IsListening = IsKeyboardFocused;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!IsListening)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        var key = HotkeyBinding.ResolveKey(e.Key, e.SystemKey);

        // Tab/Shift+Tab navigate; pass through without marking handled.
        if (HotkeyBinding.IsTabKey(key))
            return;

        e.Handled = true;

        // A modifier on its own is not a combination.
        if (HotkeyBinding.IsBareModifier(key))
        {
            return;
        }

        if (key == Key.Escape)
        {
            Combo = string.Empty;
            Keyboard.ClearFocus();
            return;
        }

        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);

        // Reading the modifiers off the keyboard keeps Ctrl held down while a key is pressed and
        // released, which is when Windows reports the key-up and the box would otherwise see none.
        uint modifiers = 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= HotkeyBinding.ModAlt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= HotkeyBinding.ModControl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= HotkeyBinding.ModShift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= HotkeyBinding.ModWin;

        if (modifiers == 0)
            return;

        Combo = HotkeyBinding.Create(modifiers, virtualKey);
        Keyboard.ClearFocus();
    }

    private static void OnComboChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var box = (HotkeyCaptureBox)element;
        box.RefreshDisplay();

        // The box owns its setting, so a page only has to name the key.
        if (box._loadingSetting) return;

        var key = box.SettingKey;
        if (string.IsNullOrWhiteSpace(key)) return;

        SettingsManager.Save(key, box.Combo ?? string.Empty);
        HotkeyChangeSignal.Notify();
    }

    private static void OnSettingKeyChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var box = (HotkeyCaptureBox)element;
        var key = e.NewValue as string;

        if (string.IsNullOrWhiteSpace(key)) return;

        box._loadingSetting = true;
        try
        {
            box.Combo = SettingsManager.Get(key, string.Empty);
        }
        finally
        {
            box._loadingSetting = false;
        }
    }

    private bool _loadingSetting;

    private static void OnListeningChanged(DependencyObject element, DependencyPropertyChangedEventArgs e) =>
        ((HotkeyCaptureBox)element).RefreshDisplay();

    private void RefreshDisplay() =>
        Display = IsListening ? "PRESS KEYS" : HotkeyBinding.Format(Combo);
}
