using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Nitrous.Diagnostics;
using Nitrous.Managers;
using Nitrous.Mvvm;

namespace Nitrous.Ui;

/// <summary>Choices shown by the first-run setup overlay and its Setup-page entry point.</summary>
public sealed class FirstRunSetupViewModel : ObservableObject
{
    private readonly DashboardViewModel _dashboard;
    private bool _isOpen;
    private bool _addStartMenuShortcut;
    private bool _startWithWindows;
    private bool _hideTrayIcon;
    private string _statusText = string.Empty;

    public FirstRunSetupViewModel(DashboardViewModel dashboard)
    {
        _dashboard = dashboard;
        var isFirstRun = SettingsManager.Get("SetupCompleted", 0) != 1;
        _isOpen = isFirstRun;
        if (_isOpen) Logger.Info("[setup] Overlay opened for first-run setup.");
        _addStartMenuShortcut = isFirstRun ||
                                !string.IsNullOrWhiteSpace(SettingsManager.Get("StartMenuShortcutExe", string.Empty));
        _startWithWindows = isFirstRun || SettingsManager.Get(
            "SetupStartWithWindows", dashboard.RunOnStartup ? 1 : 0) == 1;
        _hideTrayIcon = SettingsManager.Get("ShowTrayIcon", 1) != 1;

        FinishCommand = new RelayCommand(async _ => await FinishAsync());
        CancelCommand = new RelayCommand(_ => Cancel());
    }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool AddStartMenuShortcut
    {
        get => _addStartMenuShortcut;
        set => SetProperty(ref _addStartMenuShortcut, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetProperty(ref _startWithWindows, value);
    }

    public bool HideTrayIcon
    {
        get => _hideTrayIcon;
        set => SetProperty(ref _hideTrayIcon, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public RelayCommand FinishCommand { get; }
    public RelayCommand CancelCommand { get; }

    public void Open(bool repairShortcut = true)
    {
        if (SettingsManager.Get("SetupCompleted", 0) == 1)
        {
            AddStartMenuShortcut = !string.IsNullOrWhiteSpace(
                SettingsManager.Get("StartMenuShortcutExe", string.Empty));
            StartWithWindows = SettingsManager.Get(
                "SetupStartWithWindows", _dashboard.RunOnStartup ? 1 : 0) == 1;
            HideTrayIcon = SettingsManager.Get("ShowTrayIcon", 1) != 1;
        }

        StatusText = string.Empty;
        IsOpen = true;
        Logger.Info("[setup] Overlay opened.");

        // Let WPF render the overlay before the optional COM shortcut repair runs.
        if (repairShortcut)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(ShortcutManager.RepairIfWanted));
        }
    }

    internal void CloseForCapture() => IsOpen = false;

    private async Task FinishAsync()
    {
        StatusText = string.Empty;
        if (!ShortcutManager.ApplyChoice(AddStartMenuShortcut, out var shortcutError))
        {
            StatusText = $"Start Menu shortcut: {shortcutError}";
            return;
        }

        var (startupApplied, startupError) = await _dashboard.ApplyStartupChoiceAsync(StartWithWindows);
        if (!startupApplied)
        {
            StatusText = $"Windows startup: {startupError}";
            return;
        }

        _dashboard.ShowTrayIcon = !HideTrayIcon;
        if (!SettingsManager.TrySave("SetupCompleted", 1))
        {
            StatusText = "Nitrous could not save that setup is complete. Please try Finish again.";
            return;
        }

        IsOpen = false;
        Logger.Info("[setup] Overlay closed with Finish.");
    }

    private void Cancel()
    {
        StatusText = string.Empty;
        IsOpen = false;
        Logger.Info("[setup] Overlay closed with Cancel.");
    }
}
