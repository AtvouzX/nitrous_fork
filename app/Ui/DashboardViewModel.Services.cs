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

public partial class DashboardViewModel
{
    private bool _isOperatingServices;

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
            }
        }
    }

    public bool HasSelectedAcerService => SelectedAcerService != null;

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

    private bool _isStopAllConfirmVisible;

    public bool IsStopAllConfirmVisible
    {
        get => _isStopAllConfirmVisible;
        set => SetProperty(ref _isStopAllConfirmVisible, value);
    }

    private string _stopAllConfirmMessage = string.Empty;

    public string StopAllConfirmMessage
    {
        get => _stopAllConfirmMessage;
        private set => SetProperty(ref _stopAllConfirmMessage, value);
    }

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

    private void InitializeServices()
    {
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
            string busyText = shouldStop
                ? $"STOPPING {target.ServiceName.ToUpperInvariant()}..."
                : $"STARTING {target.ServiceName.ToUpperInvariant()}...";

            await ExecuteServiceOperationAsync(busyText, () => shouldStop
                ? AcerServiceManager.StopAndDisableSingleAsync(target.ServiceName)
                : AcerServiceManager.RestoreAndStartSingleAsync(target.ServiceName));
        });

        StopRecommendedAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "STOPPING RECOMMENDED SERVICES...",
                AcerServiceManager.StopAndDisableRecommendedAsync);
        });

        RequestStopAllAcerServicesCommand = new RelayCommand(_ =>
        {
            if (IsOperatingAcerServices || AcerServicesAllActionableCount == 0) return;

            StopAllConfirmMessage = AcerServicesAiCameraRunningCount > 0
                ? $"Stop & disable all {AcerServicesAllActionableCount} active/enabled Acer services? This includes {AcerServicesAiCameraRunningCount} AI Camera / PurifiedView service(s) (standard webcam UVC still works)."
                : $"Stop & disable all {AcerServicesAllActionableCount} active/enabled Acer services? You can restore any service later with its saved startup type.";

            IsStopAllConfirmVisible = true;
        });

        ConfirmStopAllAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "STOPPING ALL ACER SERVICES...",
                AcerServiceManager.StopAndDisableAllAsync);
        });

        CancelStopAllAcerServicesCommand = new RelayCommand(_ =>
        {
            IsStopAllConfirmVisible = false;
        });

        RestoreAllAcerServicesCommand = new RelayCommand(async _ =>
        {
            await ExecuteServiceOperationAsync(
                "RESTORING ACER SERVICES...",
                AcerServiceManager.RestoreAndStartAllAsync);
        });

        _ = RefreshBatteryHealthAsync();
        if (!IsTestHost())
        {
            _ = RefreshAcerServicesAsync();
        }
    }

    private async Task ExecuteServiceOperationAsync(string busyText, Func<Task> operation)
    {
        if (IsOperatingAcerServices) return;
        IsStopAllConfirmVisible = false;
        IsOperatingAcerServices = true;
        AcerServicesBusyText = busyText;
        try
        {
            await operation();
            await RefreshAcerServicesAsync();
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
        var summary = await Task.Run(AcerServiceManager.GetServiceSummary);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null
            && !dispatcher.HasShutdownStarted
            && !dispatcher.HasShutdownFinished
            && dispatcher.Thread.IsAlive)
        {
            if (dispatcher.CheckAccess())
            {
                ApplyAcerServiceSummary(summary);
            }
            else
            {
                await dispatcher.InvokeAsync(() => ApplyAcerServiceSummary(summary));
            }
        }
        else
        {
            ApplyAcerServiceSummary(summary);
        }
    }

    internal void ApplyAcerServiceSummary(AcerServiceSummary summary)
    {
        if (_disposed) return;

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
