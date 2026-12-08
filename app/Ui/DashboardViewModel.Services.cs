using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Application = System.Windows.Application;

namespace Nitrous.Ui;

internal enum AcerServicePromptKind
{
    None = 0,
    ConfirmStopAll = 1,
    ConfirmEnableLockKeyOsd = 2,
}

internal enum AcerServicePromptOwner
{
    None = 0,
    Settings = 1,
    ServicesWindow = 2,
}

public partial class DashboardViewModel
{
    internal const string LockKeyOsdSettingKey = "LockKeyOsdEnabled";

    private bool _isOperatingServices;
    private int _serviceRefreshGeneration;
    private bool _lockKeyOsdEnabled;
    private AcerServicePromptKind _activeServicePrompt;
    private AcerServicePromptOwner _activeServicePromptOwner;
    private string _activeServicePromptMessage = string.Empty;

    public bool LockKeyOsdEnabled
    {
        get => _lockKeyOsdEnabled;
        private set
        {
            if (SetProperty(ref _lockKeyOsdEnabled, value))
            {
                OnPropertyChanged(nameof(ShowLockKeyOsdAutostartAdvisory));
            }
        }
    }

    public bool ShowLockKeyOsdAutostartAdvisory => LockKeyOsdEnabled && _startupTaskState == false;

    internal AcerServicePromptKind ActiveServicePrompt => _activeServicePrompt;
    internal AcerServicePromptOwner ActiveServicePromptOwner => _activeServicePromptOwner;

    public bool IsLockKeyOsdConfirmVisible =>
        _activeServicePrompt == AcerServicePromptKind.ConfirmEnableLockKeyOsd;

    public bool IsSettingsLockKeyOsdConfirmVisible =>
        IsLockKeyOsdConfirmVisible && _activeServicePromptOwner != AcerServicePromptOwner.ServicesWindow;

    public bool IsServicesWindowLockKeyOsdConfirmVisible =>
        IsLockKeyOsdConfirmVisible && _activeServicePromptOwner == AcerServicePromptOwner.ServicesWindow;

    public string LockKeyOsdConfirmMessage =>
        IsLockKeyOsdConfirmVisible ? _activeServicePromptMessage : string.Empty;

    public bool IsOperatingAcerServices
    {
        get => _isOperatingServices;
        private set
        {
            if (SetProperty(ref _isOperatingServices, value))
            {
                OnPropertyChanged(nameof(CanOperateAcerServices));
                OnPropertyChanged(nameof(CanStopRecommended));
                OnPropertyChanged(nameof(CanStopAll));
                OnPropertyChanged(nameof(CanRestoreAll));
            }
        }
    }

    public bool CanOperateAcerServices => !IsOperatingAcerServices;

    private string _acerServicesBusyText = string.Empty;

    public string AcerServicesBusyText
    {
        get => _acerServicesBusyText;
        private set
        {
            if (SetProperty(ref _acerServicesBusyText, value))
            {
                OnPropertyChanged(nameof(AcerServicesBusyVisibility));
            }
        }
    }

    public Visibility AcerServicesBusyVisibility =>
        string.IsNullOrEmpty(AcerServicesBusyText) ? Visibility.Collapsed : Visibility.Visible;

    private string _acerServicesStatusText = "Scanning...";

    public string AcerServicesStatusText
    {
        get => _acerServicesStatusText;
        set => SetProperty(ref _acerServicesStatusText, value);
    }

    private string _acerServicesSummaryLine = "SCANNING ACER SERVICES...";

    public string AcerServicesSummaryLine
    {
        get => _acerServicesSummaryLine;
        private set => SetProperty(ref _acerServicesSummaryLine, value);
    }

    public ObservableCollection<AcerServiceInfo> AcerServicesList { get; } = new();

    private AcerServiceInfo? _selectedAcerService;

    public AcerServiceInfo? SelectedAcerService
    {
        get => _selectedAcerService;
        set
        {
            if (SetProperty(ref _selectedAcerService, value))
            {
                OnPropertyChanged(nameof(HasSelectedAcerService));
                OnPropertyChanged(nameof(IsSelectedServiceQuickAccessOsd));
            }
        }
    }

    public bool HasSelectedAcerService => SelectedAcerService != null;
    public bool IsSelectedServiceQuickAccessOsd =>
        SelectedAcerService != null && AcerServiceCatalog.IsQuickAccessOsdService(SelectedAcerService.ServiceName);

    private int _acerServicesTotalCount;

    public int AcerServicesTotalCount
    {
        get => _acerServicesTotalCount;
        private set
        {
            if (SetProperty(ref _acerServicesTotalCount, value))
            {
                OnPropertyChanged(nameof(HasDetectedAcerServices));
                OnPropertyChanged(nameof(NoAcerServicesVisibility));
            }
        }
    }

    public bool HasDetectedAcerServices => AcerServicesTotalCount > 0;

    public Visibility NoAcerServicesVisibility =>
        HasDetectedAcerServices ? Visibility.Collapsed : Visibility.Visible;

    private int _acerServicesRunningCount;

    public int AcerServicesRunningCount
    {
        get => _acerServicesRunningCount;
        private set => SetProperty(ref _acerServicesRunningCount, value);
    }

    private int _acerServicesDisabledCount;

    public int AcerServicesDisabledCount
    {
        get => _acerServicesDisabledCount;
        private set => SetProperty(ref _acerServicesDisabledCount, value);
    }

    private int _acerServicesRecommendedActionableCount;

    public int AcerServicesRecommendedActionableCount
    {
        get => _acerServicesRecommendedActionableCount;
        private set
        {
            if (SetProperty(ref _acerServicesRecommendedActionableCount, value))
            {
                OnPropertyChanged(nameof(CanStopRecommended));
            }
        }
    }

    private int _acerServicesAllActionableCount;

    public int AcerServicesAllActionableCount
    {
        get => _acerServicesAllActionableCount;
        private set
        {
            if (SetProperty(ref _acerServicesAllActionableCount, value))
            {
                OnPropertyChanged(nameof(CanStopAll));
            }
        }
    }

    private int _acerServicesRestorableCount;

    public int AcerServicesRestorableCount
    {
        get => _acerServicesRestorableCount;
        private set
        {
            if (SetProperty(ref _acerServicesRestorableCount, value))
            {
                OnPropertyChanged(nameof(CanRestoreAll));
            }
        }
    }

    private int _acerServicesAiCameraRunningCount;

    public int AcerServicesAiCameraRunningCount
    {
        get => _acerServicesAiCameraRunningCount;
        private set => SetProperty(ref _acerServicesAiCameraRunningCount, value);
    }

    public bool CanStopRecommended => !IsOperatingAcerServices && AcerServicesRecommendedActionableCount > 0;
    public bool CanStopAll => !IsOperatingAcerServices && AcerServicesAllActionableCount > 0;
    public bool CanRestoreAll => !IsOperatingAcerServices && AcerServicesRestorableCount > 0;

    public bool IsStopAllConfirmVisible => _activeServicePrompt == AcerServicePromptKind.ConfirmStopAll;

    public string StopAllConfirmMessage =>
        IsStopAllConfirmVisible ? _activeServicePromptMessage : string.Empty;

    private string _batteryHealthText = "EVALUATING...";

    public string BatteryHealthText
    {
        get => _batteryHealthText;
        set => SetProperty(ref _batteryHealthText, value);
    }

    private string _batteryHealthPercentText = "--%";

    public string BatteryHealthPercentText
    {
        get => _batteryHealthPercentText;
        set => SetProperty(ref _batteryHealthPercentText, value);
    }

    private string _batteryCycleText = "--";

    public string BatteryCycleText
    {
        get => _batteryCycleText;
        set => SetProperty(ref _batteryCycleText, value);
    }

    private string _batteryMwhText = "--";

    public string BatteryMwhText
    {
        get => _batteryMwhText;
        set => SetProperty(ref _batteryMwhText, value);
    }

    public ICommand RefreshAcerServicesCommand { get; private set; } = null!;
    public ICommand ToggleSingleAcerServiceCommand { get; private set; } = null!;
    public ICommand StopRecommendedAcerServicesCommand { get; private set; } = null!;
    public ICommand RequestStopAllAcerServicesCommand { get; private set; } = null!;
    public ICommand ConfirmStopAllAcerServicesCommand { get; private set; } = null!;
    public ICommand CancelStopAllAcerServicesCommand { get; private set; } = null!;
    public ICommand RestoreAllAcerServicesCommand { get; private set; } = null!;
    public ICommand ToggleLockKeyOsdCommand { get; private set; } = null!;
    public ICommand ConfirmEnableLockKeyOsdCommand { get; private set; } = null!;
    public ICommand CancelEnableLockKeyOsdCommand { get; private set; } = null!;
    public ICommand EnableStartupForLockKeyOsdCommand { get; private set; } = null!;

    private void InitializeServices()
    {
        _lockKeyOsdEnabled = SettingsManager.Get(LockKeyOsdSettingKey, 0) == 1;

        RefreshAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync("SCANNING SERVICES...", () => Task.CompletedTask);
        });

        ToggleSingleAcerServiceCommand = new RelayCommand(async param =>
        {
            AcerServiceInfo? target = param as AcerServiceInfo;
            if (target == null && param is string serviceName)
            {
                target = AcerServicesList.FirstOrDefault(s =>
                    string.Equals(s.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
            }

            if (target == null) return;

            bool shouldStop = target.IsRunning;
            bool isQaOsd = AcerServiceCatalog.IsQuickAccessOsdService(target.ServiceName);
            string busyText = shouldStop
                ? $"STOPPING {target.ServiceName.ToUpperInvariant()}..."
                : $"STARTING {target.ServiceName.ToUpperInvariant()}...";

            await ExecuteServiceOperationAsync(
                busyText,
                () => shouldStop
                    ? AcerServiceManager.StopAndDisableSingleAsync(target.ServiceName)
                    : AcerServiceManager.RestoreAndStartSingleAsync(target.ServiceName),
                afterRefresh: () =>
                {
                    if (!isQaOsd) return;
                    if (shouldStop) EnableLockKeyOsdIfQuickAccessStopped("single-service stop");
                    else if (HasRunningQuickAccessOsdService()) SetLockKeyOsdEnabled(false);
                });
        });

        StopRecommendedAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "STOPPING RECOMMENDED SERVICES...",
                AcerServiceManager.StopAndDisableRecommendedAsync,
                afterRefresh: () =>
                {
                    if (HasAnyQuickAccessOsdService()) EnableLockKeyOsdIfQuickAccessStopped("recommended preset");
                });
        });

        RequestStopAllAcerServicesCommand = new RelayCommand(_ =>
        {
            if (IsOperatingAcerServices || AcerServicesAllActionableCount == 0) return;

            string msg = AcerServicesAiCameraRunningCount > 0
                ? $"Stop & disable all {AcerServicesAllActionableCount} active/enabled Acer services? This includes {AcerServicesAiCameraRunningCount} AI Camera / PurifiedView service(s) (standard webcam UVC still works)."
                : $"Stop & disable all {AcerServicesAllActionableCount} active/enabled Acer services? You can restore any service later with its saved startup type.";

            SetServicePrompt(AcerServicePromptKind.ConfirmStopAll, AcerServicePromptOwner.ServicesWindow, msg);
        });

        ConfirmStopAllAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "STOPPING ALL ACER SERVICES...",
                AcerServiceManager.StopAndDisableAllAsync,
                afterRefresh: () =>
                {
                    if (HasAnyQuickAccessOsdService()) EnableLockKeyOsdIfQuickAccessStopped("stop-all");
                });
        });

        CancelStopAllAcerServicesCommand = new RelayCommand(_ => ClearServicePrompt());

        RestoreAllAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "RESTORING ACER SERVICES...",
                AcerServiceManager.RestoreAndStartAllAsync,
                afterRefresh: () =>
                {
                    if (HasAnyQuickAccessOsdService() && HasRunningQuickAccessOsdService())
                    {
                        SetLockKeyOsdEnabled(false);
                    }
                });
        });

        ToggleLockKeyOsdCommand = new RelayCommand(async param =>
        {
            if (IsOperatingAcerServices) return;

            if (!LockKeyOsdEnabled)
            {
                var owner = string.Equals(param as string, "ServicesWindow", StringComparison.OrdinalIgnoreCase)
                    ? AcerServicePromptOwner.ServicesWindow
                    : AcerServicePromptOwner.Settings;
                SetServicePrompt(AcerServicePromptKind.ConfirmEnableLockKeyOsd, owner, BuildLockKeyOsdConfirmMessage());
                return;
            }

            await ExecuteServiceOperationAsync("RESTORING QUICK ACCESS OSD...", async () =>
            {
                SetLockKeyOsdEnabled(false);
                await AcerServiceManager.RestoreAndStartQuickAccessOsdServicesAsync();
            });
        });

        ConfirmEnableLockKeyOsdCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "ENABLING LOCK KEY OSD...",
                AcerServiceManager.StopAndDisableQuickAccessOsdServicesAsync,
                afterRefresh: () => EnableLockKeyOsdIfQuickAccessStopped("Lock Key OSD confirm"));
        });

        CancelEnableLockKeyOsdCommand = new RelayCommand(_ => ClearServicePrompt());
        EnableStartupForLockKeyOsdCommand = new RelayCommand(_ => RunOnStartup = true);

        _ = RefreshBatteryHealthAsync();
        if (!IsTestHost())
        {
            _ = RefreshAcerServicesAsync();
        }
    }

    internal void SyncLockKeyOsdState()
    {
        bool enabled = SettingsManager.Get(LockKeyOsdSettingKey, 0) == 1;
        if (LockKeyOsdEnabled != enabled)
        {
            LockKeyOsdEnabled = enabled;
        }
    }

    private string BuildLockKeyOsdConfirmMessage()
    {
        var detectedQa = AcerServicesList
            .Where(s => AcerServiceCatalog.IsQuickAccessOsdService(s.ServiceName))
            .Select(s => s.ServiceName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        string targets = detectedQa.Count > 0
            ? string.Join(" and ", detectedQa)
            : "AcerQAAgentSvis / QASvc";

        string baseMessage =
            $"Enabling Nitrous Lock Key OSD will stop and disable {targets} to prevent duplicate Caps/Num Lock overlays. Turning this off later restores the service.";

        return _startupTaskState == true
            ? baseMessage
            : $"{baseMessage} Enable Startup so Nitrous runs at logon and keeps the Lock Key OSD active after reboot.";
    }

    private bool HasAnyQuickAccessOsdService() =>
        AcerServicesList.Any(s => AcerServiceCatalog.IsQuickAccessOsdService(s.ServiceName));

    private bool HasRunningQuickAccessOsdService() =>
        AcerServicesList.Any(s => AcerServiceCatalog.IsQuickAccessOsdService(s.ServiceName) && s.IsRunning);

    private void EnableLockKeyOsdIfQuickAccessStopped(string source)
    {
        if (!HasRunningQuickAccessOsdService())
        {
            SetLockKeyOsdEnabled(true);
            return;
        }

        LogManager.Warn(
            $"Skipped enabling Lock Key OSD after {source}: Quick Access service is still running.",
            "DashboardVM");
    }

    private void SetLockKeyOsdEnabled(bool enabled)
    {
        int desiredRaw = enabled ? 1 : 0;
        if (LockKeyOsdEnabled == enabled && SettingsManager.Get(LockKeyOsdSettingKey, 0) == desiredRaw)
        {
            if (LogManager.IsDebugEnabled)
            {
                LogManager.Debug($"Lock Key OSD already {(enabled ? "enabled" : "disabled")}; skipping write.", "DashboardVM");
            }
            return;
        }

        SettingsManager.Save(LockKeyOsdSettingKey, desiredRaw);
        LogManager.Info($"Lock Key OSD {(enabled ? "enabled" : "disabled")}.", "DashboardVM");

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null
            && !dispatcher.HasShutdownStarted
            && !dispatcher.HasShutdownFinished
            && dispatcher.Thread.IsAlive
            && !dispatcher.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(() =>
            {
                if (!_disposed)
                {
                    LockKeyOsdEnabled = enabled;
                }
            });
            return;
        }

        LockKeyOsdEnabled = enabled;
    }

    internal void OnServicesWindowClosed()
    {
        if (_activeServicePrompt == AcerServicePromptKind.ConfirmStopAll ||
            _activeServicePromptOwner == AcerServicePromptOwner.ServicesWindow)
        {
            ClearServicePrompt();
        }
    }

    private void SetServicePrompt(AcerServicePromptKind kind, AcerServicePromptOwner owner, string message)
    {
        _activeServicePrompt = kind;
        _activeServicePromptOwner = owner;
        _activeServicePromptMessage = message;
        NotifyServicePromptProperties();
    }

    private void ClearServicePrompt()
    {
        if (_activeServicePrompt == AcerServicePromptKind.None) return;
        _activeServicePrompt = AcerServicePromptKind.None;
        _activeServicePromptOwner = AcerServicePromptOwner.None;
        _activeServicePromptMessage = string.Empty;
        NotifyServicePromptProperties();
    }

    private void NotifyServicePromptProperties()
    {
        OnPropertyChanged(nameof(IsStopAllConfirmVisible));
        OnPropertyChanged(nameof(StopAllConfirmMessage));
        OnPropertyChanged(nameof(IsLockKeyOsdConfirmVisible));
        OnPropertyChanged(nameof(IsSettingsLockKeyOsdConfirmVisible));
        OnPropertyChanged(nameof(IsServicesWindowLockKeyOsdConfirmVisible));
        OnPropertyChanged(nameof(LockKeyOsdConfirmMessage));
    }

    private async Task ExecuteServiceOperationAsync(string busyText, Func<Task> operation, Action? afterRefresh = null)
    {
        if (IsOperatingAcerServices) return;
        ClearServicePrompt();
        IsOperatingAcerServices = true;
        AcerServicesBusyText = busyText;
        try
        {
            await operation();
            await RefreshAcerServicesAsync();
            afterRefresh?.Invoke();
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Acer service operation failed ({busyText}): {ex.Message}", "DashboardVM");
        }
        finally
        {
            IsOperatingAcerServices = false;
            AcerServicesBusyText = string.Empty;
        }
    }

    public async Task RefreshAcerServicesAsync()
    {
        int generation = System.Threading.Interlocked.Increment(ref _serviceRefreshGeneration);
        var summary = await Task.Run(AcerServiceManager.GetServiceSummary);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null
            && !dispatcher.HasShutdownStarted
            && !dispatcher.HasShutdownFinished
            && dispatcher.Thread.IsAlive)
        {
            if (dispatcher.CheckAccess())
            {
                ApplyAcerServiceSummary(summary, generation);
            }
            else
            {
                await dispatcher.InvokeAsync(() => ApplyAcerServiceSummary(summary, generation));
            }
        }
        else
        {
            ApplyAcerServiceSummary(summary, generation);
        }
    }

    internal void ApplyAcerServiceSummary(AcerServiceSummary summary, int? generation = null)
    {
        if (_disposed) return;
        if (generation.HasValue && generation.Value != System.Threading.Volatile.Read(ref _serviceRefreshGeneration)) return;

        string? prevSelectedName = SelectedAcerService?.ServiceName;

        AcerServicesTotalCount = summary.TotalFound;
        AcerServicesRunningCount = summary.RunningCount;
        AcerServicesDisabledCount = summary.DisabledCount;
        AcerServicesRecommendedActionableCount = summary.RecommendedActionableCount;
        AcerServicesAllActionableCount = summary.AllActionableCount;
        AcerServicesRestorableCount = summary.RestorableCount;
        AcerServicesAiCameraRunningCount = summary.AiCameraRunningCount;

        if (summary.TotalFound == 0)
        {
            AcerServicesStatusText = "No Acer services found";
            AcerServicesSummaryLine = "NO ACER SERVICES DETECTED";
            AcerServicesList.Clear();
            SelectedAcerService = null;
            return;
        }

        AcerServicesStatusText = summary.RunningCount > 0
            ? $"{summary.RunningCount} running · {summary.DisabledCount} disabled"
            : summary.DisabledCount == summary.TotalFound
                ? $"All {summary.TotalFound} stopped & disabled"
                : $"0 running · {summary.DisabledCount} disabled";

        AcerServicesSummaryLine =
            $"{summary.TotalFound} DETECTED · {summary.RunningCount} RUNNING · {summary.DisabledCount} DISABLED";

        AcerServicesList.Clear();
        foreach (var s in summary.Services)
        {
            AcerServicesList.Add(s);
        }

        SelectedAcerService = !string.IsNullOrEmpty(prevSelectedName)
            ? AcerServicesList.FirstOrDefault(s =>
                string.Equals(s.ServiceName, prevSelectedName, StringComparison.OrdinalIgnoreCase))
              ?? AcerServicesList.FirstOrDefault()
            : AcerServicesList.FirstOrDefault();
    }

    private async Task RefreshBatteryHealthAsync()
    {
        var health = await Task.Run(() => BatteryManager.GetBatteryHealth());
        _ = Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (health != null && health.Value.DesignedCapacity > 0)
            {
                var val = health.Value;
                BatteryHealthText = $"{val.FullChargedCapacity:N0} / {val.DesignedCapacity:N0} MWH";
                BatteryHealthPercentText = $"{val.HealthPercent:0.0}%";
                BatteryCycleText = $"{val.CycleCount}";
                BatteryMwhText = $"{val.FullChargedCapacity:N0}";
            }
            else
            {
                BatteryHealthText = "ACPI DATA MISSING";
                BatteryHealthPercentText = "--%";
                BatteryCycleText = "--";
                BatteryMwhText = "--";
            }
        });
    }
}
