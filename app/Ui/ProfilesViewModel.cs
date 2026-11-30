using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Mvvm;

namespace Nitrous.Ui;

public sealed record ProfileOption(int Value, string Name);

public sealed class ProfileChip : ObservableObject
{
    private bool _isActive;
    private bool _isSelected;
    private bool _isEnabled = true;

    public ProfileChip(string id, string name, string summary)
    {
        Id = id;
        Name = name;
        Summary = summary;
    }

    public string Id { get; }
    public string Name { get; }
    public string Summary { get; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }
}

public sealed class ProfilesViewModel : ObservableObject
{
    private readonly DashboardViewModel _dashboard;
    private readonly System.Collections.Generic.List<UserProfile> _profiles;
    private string _selectedId = string.Empty;
    private string _pendingId = string.Empty;
    private string? _editingId;
    private string _summaryText = string.Empty;
    private string _statusText = "Choose a profile to review its settings.";
    private string _editName = string.Empty;
    private int _editPower;
    private int _editBoost = -1;
    private int _editRefresh;
    private int _editFan;
    private int _editFanPercent = 70;
    private bool _editAutoOnAc;
    private bool _isEditorOpen;
    private bool _isApplying;
    private string? _profileChangesNeedApplyId;
    private bool _canDelete;
    private string _validationText = string.Empty;
    private IReadOnlyList<ProfileOption> _powerOptions = Array.Empty<ProfileOption>();
    private IReadOnlyList<ProfileOption> _boostOptions = Array.Empty<ProfileOption>();
    private IReadOnlyList<ProfileOption> _refreshOptions = Array.Empty<ProfileOption>();
    private IReadOnlyList<ProfileOption> _fanOptions = Array.Empty<ProfileOption>();

    public ProfilesViewModel(DashboardViewModel dashboard)
    {
        _dashboard = dashboard;
        _profiles = ProfileManager.Load();
        _selectedId = ProfileManager.GetActiveId();
        if (_profiles.All(profile => profile.Id != _selectedId))
        {
            _selectedId = _profiles[0].Id;
            ProfileManager.SetActiveId(_selectedId);
        }

        _pendingId = _selectedId;
        Items = new ObservableCollection<ProfileChip>();
        RebuildItems();
        BuildRefreshOptions();
        BuildFanOptions();
        RefreshPowerOptions();
        RefreshBoostOptions();
        UpdateSummary(FindById(_pendingId));
        UpdateActiveChip();

        SelectCommand = new RelayCommand(parameter => PreviewSelection(parameter?.ToString()));
        ApplyCommand = new RelayCommand(async _ => await ApplyPendingAsync());
        NewCommand = new RelayCommand(_ => OpenNewEditor());
        EditCommand = new RelayCommand(_ => OpenEditEditor());
        SaveCommand = new RelayCommand(_ => Save());
        DeleteCommand = new RelayCommand(async _ => await DeleteAsync());
        CancelCommand = new RelayCommand(_ => IsEditorOpen = false);
    }

    public ObservableCollection<ProfileChip> Items { get; }
    public RelayCommand SelectCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand CancelCommand { get; }

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsApplying
    {
        get => _isApplying;
        private set
        {
            if (!SetProperty(ref _isApplying, value)) return;
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanManageProfiles));
            OnPropertyChanged(nameof(ApplyButtonText));
            UpdateActiveChip();
        }
    }

    public bool CanApply => !IsApplying &&
        FindById(_pendingId) != null &&
        (_pendingId != _selectedId || _profileChangesNeedApplyId == _pendingId);

    public bool CanManageProfiles => !IsApplying;

    public string ApplyButtonText => IsApplying
        ? "APPLYING…"
        : $"APPLY {FindById(_pendingId)?.Name ?? "PROFILE"}";

    public string EditName
    {
        get => _editName;
        set => SetProperty(ref _editName, value);
    }

    public int EditPower
    {
        get => _editPower;
        set => SetProperty(ref _editPower, value);
    }

    public int EditBoost
    {
        get => _editBoost;
        set => SetProperty(ref _editBoost, value);
    }

    public int EditRefresh
    {
        get => _editRefresh;
        set => SetProperty(ref _editRefresh, value);
    }

    public int EditFan
    {
        get => _editFan;
        set
        {
            if (!SetProperty(ref _editFan, value)) return;
            OnPropertyChanged(nameof(IsFixedFan));
        }
    }

    public int EditFanPercent
    {
        get => _editFanPercent;
        set => SetProperty(ref _editFanPercent, FanSafety.Clamp(value));
    }

    public bool EditAutoOnAc
    {
        get => _editAutoOnAc;
        set => SetProperty(ref _editAutoOnAc, value);
    }

    public bool IsFixedFan => _editFan == 2;

    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        set => SetProperty(ref _isEditorOpen, value);
    }

    public bool CanDelete
    {
        get => _canDelete;
        private set => SetProperty(ref _canDelete, value);
    }

    public string ValidationText
    {
        get => _validationText;
        private set => SetProperty(ref _validationText, value);
    }

    public IReadOnlyList<ProfileOption> PowerOptions
    {
        get => _powerOptions;
        private set => SetProperty(ref _powerOptions, value);
    }

    public IReadOnlyList<ProfileOption> BoostOptions
    {
        get => _boostOptions;
        private set => SetProperty(ref _boostOptions, value);
    }

    public IReadOnlyList<ProfileOption> RefreshOptions
    {
        get => _refreshOptions;
        private set => SetProperty(ref _refreshOptions, value);
    }

    public IReadOnlyList<ProfileOption> FanOptions
    {
        get => _fanOptions;
        private set => SetProperty(ref _fanOptions, value);
    }

    public void RefreshPowerOptions()
    {
        var options = new[]
        {
            new ProfileOption((int)PowerProfile.Quiet, "Quiet"),
            new ProfileOption((int)PowerProfile.Balanced, "Balanced"),
            new ProfileOption((int)PowerProfile.Performance, "Performance")
        };

        PowerOptions = _dashboard.IsTurboSupported
            ? options.Append(new ProfileOption((int)PowerProfile.Turbo, "Turbo")).ToArray()
            : options;
    }

    public void UpdateActiveRefreshRate(int refreshHz)
    {
        var activeId = ProfileManager.GetActiveId();
        var active = FindById(activeId);
        if (active == null) return;

        active.RefreshHz = Math.Max(0, refreshHz);
        ProfileManager.SaveProfiles(_profiles);
        RebuildItems();
        if (string.Equals(_pendingId, activeId, StringComparison.OrdinalIgnoreCase))
            UpdateSummary(active);
    }

    public void RefreshBoostOptions()
    {
        BoostOptions = new[] { new ProfileOption(-1, "Leave unchanged") }
            .Concat(_dashboard.BoostModes.Select(option => new ProfileOption(option.Value, option.Name)))
            .ToArray();
    }

    public void SyncActive(PowerProfile power, FanProfile fan, int refreshHz, bool isOnline)
    {
        if (IsEditorOpen || IsApplying) return;

        var previousActiveId = _selectedId;

        var stateMatches = _profiles.Where(profile =>
            profile.PowerMode == (int)power &&
            FanMatches(profile, fan) &&
            (profile.RefreshHz == 0 || profile.RefreshHz == refreshHz))
            .ToList();

        var preferredId = ProfileManager.GetActiveId();
        var active = stateMatches.FirstOrDefault(profile => profile.Id == preferredId) ??
                     stateMatches.FirstOrDefault(profile =>
                         profile.BoostMode < 0 || profile.BoostMode == CurrentBoostMode(isOnline));
        _selectedId = active?.Id ??
                      (_profileChangesNeedApplyId == previousActiveId ? previousActiveId : string.Empty);

        // External hotkeys and AC/DC switching move the active marker. Keep an intentional
        // pending choice unless it was still pointing at the previously active profile.
        if (string.IsNullOrEmpty(_pendingId) ||
            (_pendingId == previousActiveId && _profileChangesNeedApplyId != _pendingId) ||
            FindById(_pendingId) == null)
        {
            _pendingId = _selectedId;
        }

        UpdateSummary(FindById(_pendingId));
        UpdateActiveChip();
    }

    private void BuildRefreshOptions()
    {
        RefreshOptions = new[] { new ProfileOption(0, "Leave current") }
            .Concat(DisplayManager.GetSupportedRefreshRates().Select(rate =>
                new ProfileOption(rate, $"{rate} Hz")))
            .ToArray();
    }

    private void BuildFanOptions() =>
        FanOptions =
        [
            new ProfileOption(0, "Auto"),
            new ProfileOption(1, "Max"),
            new ProfileOption(2, "Fixed speed")
        ];

    private void PreviewSelection(string? id)
    {
        if (IsApplying) return;

        var profile = FindById(id);
        if (profile == null) return;

        _pendingId = profile.Id;
        UpdateSummary(profile);
        UpdateActiveChip();
    }

    private void OpenNewEditor()
    {
        if (IsApplying) return;

        _editingId = null;
        var nameNumber = _profiles.Count + 1;
        var name = $"Profile {nameNumber}";
        while (_profiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"Profile {++nameNumber}";

        LoadEditor(ProfileManager.CreateFromCurrent(name), isNew: true);
    }

    private void OpenEditEditor()
    {
        if (IsApplying) return;

        var profile = FindById(_pendingId) ??
                      FindById(_selectedId) ??
                      FindById(ProfileManager.GetActiveId()) ??
                      _profiles[0];
        _editingId = profile.Id;
        LoadEditor(profile, isNew: false);
    }

    private void LoadEditor(UserProfile profile, bool isNew)
    {
        RefreshPowerOptions();
        RefreshBoostOptions();
        EditName = profile.Name;
        EditPower = PowerOptions.Any(option => option.Value == profile.PowerMode)
            ? profile.PowerMode
            : (int)PowerProfile.Performance;
        EditBoost = BoostOptions.Any(option => option.Value == profile.BoostMode)
            ? profile.BoostMode
            : -1;
        EditRefresh = RefreshOptions.Any(option => option.Value == profile.RefreshHz)
            ? profile.RefreshHz
            : 0;
        EditFan = profile.FanMode;
        EditFanPercent = profile.FanPercent;
        EditAutoOnAc = profile.AutoOnAc;
        CanDelete = !isNew && _profiles.Count > 1;
        ValidationText = string.Empty;
        IsEditorOpen = true;
    }

    private void Save()
    {
        if (IsApplying) return;

        var name = EditName.Trim();
        if (name.Length == 0)
        {
            ValidationText = "Enter a profile name.";
            return;
        }

        var profile = FindById(_editingId);
        var isNew = profile == null;
        profile ??= new UserProfile { Id = Guid.NewGuid().ToString("N") };
        profile.Name = name;
        profile.PowerMode = EditPower;
        profile.BoostMode = EditBoost;
        profile.RefreshHz = EditRefresh;
        profile.FanMode = EditFan;
        profile.FanPercent = FanSafety.Clamp(EditFanPercent);
        profile.AutoOnAc = EditAutoOnAc;

        if (profile.AutoOnAc)
        {
            foreach (var other in _profiles)
                if (other.Id != profile.Id)
                    other.AutoOnAc = false;
        }

        if (isNew) _profiles.Add(profile);
        ProfileManager.SaveProfiles(_profiles);
        CanDelete = _profiles.Count > 1;
        IsEditorOpen = false;
        RebuildItems();
        _pendingId = profile.Id;
        if (profile.Id == _selectedId)
            _profileChangesNeedApplyId = profile.Id;
        UpdateSummary(profile);
        UpdateActiveChip();
    }

    private async Task DeleteAsync()
    {
        if (IsApplying || _profiles.Count <= 1) return;

        var id = _editingId ?? _pendingId;
        var profile = FindById(id);
        if (profile == null) return;

        var wasPending = profile.Id == _pendingId;
        var wasActive = profile.Id == _selectedId || profile.Id == ProfileManager.GetActiveId();
        _profiles.Remove(profile);
        var replacement = _profiles[0];
        ProfileManager.SaveProfiles(_profiles);
        if (wasActive)
        {
            _selectedId = string.Empty;
            _pendingId = replacement.Id;
            if (_profileChangesNeedApplyId == profile.Id)
                _profileChangesNeedApplyId = null;
        }
        else if (wasPending)
        {
            _pendingId = _selectedId;
            if (_profileChangesNeedApplyId == profile.Id)
                _profileChangesNeedApplyId = null;
        }

        IsEditorOpen = false;
        CanDelete = _profiles.Count > 1;
        RebuildItems();
        UpdateSummary(FindById(_pendingId));
        UpdateActiveChip();
        if (wasActive) await ApplyPendingAsync();
    }

    private async Task ApplyPendingAsync()
    {
        if (IsApplying) return;

        var profile = FindById(_pendingId);
        if (profile == null) return;

        IsApplying = true;
        StatusText = $"Applying {profile.Name}…";
        var succeeded = false;
        try
        {
            // Let WPF paint the applying state before the profile's hardware operations begin.
            await Task.Yield();
            succeeded = await ApplyProfileAsync(profile);
            if (succeeded)
            {
                _selectedId = profile.Id;
                if (_profileChangesNeedApplyId == profile.Id)
                    _profileChangesNeedApplyId = null;
                ProfileManager.SetActiveId(profile.Id);
                UpdateSummary(profile);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Profiles: could not apply '{profile.Name}'.", ex);
        }
        finally
        {
            IsApplying = false;
            UpdateActiveChip();
        }

        if (!succeeded)
            StatusText = $"Could not finish applying {profile.Name}. Try again when the laptop is ready.";
    }

    private async Task<bool> ApplyProfileAsync(UserProfile profile)
    {
        try
        {
            var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                           System.Windows.Forms.PowerLineStatus.Online;
            var powerMode = (PowerProfile)profile.PowerMode;
            if (powerMode == PowerProfile.Turbo && !_dashboard.IsTurboSupported)
            {
                _dashboard.IsTurboSupported = AcerWmiManager.IsTurboModeSupported();
                RefreshPowerOptions();
                if (!_dashboard.IsTurboSupported)
                {
                    profile.PowerMode = (int)PowerProfile.Performance;
                    ProfileManager.SaveProfiles(_profiles);
                    powerMode = PowerProfile.Performance;
                }
            }

            ProfileManager.WriteSettings(profile, isOnline);

            await _dashboard.ExecutePowerCommandAsync(powerMode.ToString());

            if (profile.FanMode == 2)
            {
                _dashboard.IsCustomFanEnabled = false;
                _dashboard.IsCurveModeEnabled = false;
                var speed = FanSafety.Clamp(profile.FanPercent);
                _dashboard.CpuFanSpeed = speed;
                _dashboard.GpuFanSpeed = speed;
                SettingsManager.Save("CustomFanSpeedCpu", speed);
                SettingsManager.Save("CustomFanSpeedGpu", speed);
                await _dashboard.ExecuteFanCommandAsync(FanProfile.Medium.ToString());
            }
            else
            {
                var fan = profile.FanMode == 1 ? FanProfile.Max : FanProfile.Auto;
                await _dashboard.ExecuteFanCommandAsync(fan.ToString());
            }

            if (profile.BoostMode >= 0 &&
                _dashboard.BoostModes.Any(option => option.Value == profile.BoostMode))
                await _dashboard.ApplyBoostModeForProfileAsync(isOnline, profile.BoostMode);

            if (profile.RefreshHz > 0)
                DisplayManager.SetFixedRate(profile.RefreshHz);

            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Profiles: could not apply '{profile.Name}'.", ex);
            return false;
        }
    }

    private bool FanMatches(UserProfile profile, FanProfile current)
    {
        if (profile.FanMode == 0) return current == FanProfile.Auto;
        if (profile.FanMode == 1) return current == FanProfile.Max;
        return current == FanProfile.Medium &&
               SettingsManager.Get("CustomFanSpeedCpu", 70) == profile.FanPercent;
    }

    private int CurrentBoostMode(bool isOnline) =>
        (isOnline ? _dashboard.BoostAcMode : _dashboard.BoostDcMode)?.Value ?? -1;

    private UserProfile? FindById(string? id) =>
        _profiles.FirstOrDefault(profile => string.Equals(profile.Id, id, StringComparison.OrdinalIgnoreCase));

    private void RebuildItems()
    {
        Items.Clear();
        foreach (var profile in _profiles)
            Items.Add(new ProfileChip(profile.Id, profile.Name, BuildChipSummary(profile)));
        UpdateActiveChip();
    }

    private void UpdateActiveChip()
    {
        foreach (var chip in Items)
        {
            chip.IsActive = chip.Id == _selectedId;
            chip.IsSelected = chip.Id == _pendingId;
            chip.IsEnabled = !IsApplying;
        }

        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanManageProfiles));
        OnPropertyChanged(nameof(ApplyButtonText));
        UpdateStatusText();
    }

    private void UpdateStatusText()
    {
        if (IsApplying)
        {
            StatusText = "Applying the selected profile…";
            return;
        }

        var pending = FindById(_pendingId);
        if (pending == null)
        {
            StatusText = "Choose a profile to review its settings.";
            return;
        }

        if (_profileChangesNeedApplyId == pending.Id)
        {
            StatusText = "Saved profile changes are ready to apply.";
            return;
        }

        if (pending.Id == _selectedId)
        {
            StatusText = $"{pending.Name} is active.";
            return;
        }

        var active = FindById(_selectedId);
        StatusText = active == null
            ? $"{pending.Name} is selected. Apply when ready."
            : $"{active.Name} is active · {pending.Name} is selected.";
    }

    private string BuildChipSummary(UserProfile profile)
    {
        var power = Enum.IsDefined(typeof(PowerProfile), (PowerProfile)profile.PowerMode)
            ? ((PowerProfile)profile.PowerMode).ToString()
            : PowerProfile.Performance.ToString();
        var fan = profile.FanMode switch
        {
            1 => "Max fans",
            2 => $"Fixed {FanSafety.Clamp(profile.FanPercent)}%",
            _ => "Auto fans"
        };
        var refresh = profile.RefreshHz > 0 ? $"{profile.RefreshHz} Hz" : "Current refresh";
        return $"{power} · {fan} · {refresh}";
    }

    private void UpdateSummary(UserProfile? profile)
    {
        if (profile == null)
        {
            SummaryText = "No saved profile matches current settings.";
            return;
        }

        var power = Enum.IsDefined(typeof(PowerProfile), (PowerProfile)profile.PowerMode)
            ? ((PowerProfile)profile.PowerMode).ToString()
            : PowerProfile.Performance.ToString();
        var fan = profile.FanMode switch
        {
            1 => "Max fans",
            2 => $"Fixed fans {FanSafety.Clamp(profile.FanPercent)}%",
            _ => "Auto fans"
        };
        var boost = BoostOptions.FirstOrDefault(option => option.Value == profile.BoostMode)?.Name ?? "Boost unchanged";
        var refresh = profile.RefreshHz > 0 ? $"{profile.RefreshHz} Hz" : "Current refresh";
        SummaryText = $"{profile.Name} · {power} · {fan} · {boost} · {refresh}";
    }
}
