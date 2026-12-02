using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;

namespace Nitrous.Ui;

public partial class DashboardViewModel
{
    private bool _isOperatingServices;

    private string _acerServicesStatusText = "Scanning...";

    public string AcerServicesStatusText
    {
        get => _acerServicesStatusText;
        set => SetProperty(ref _acerServicesStatusText, value);
    }

    private string _acerServicesActionText = "STOP & DISABLE";

    public string AcerServicesActionText
    {
        get => _acerServicesActionText;
        set => SetProperty(ref _acerServicesActionText, value);
    }

    public ObservableCollection<AcerServiceInfo> AcerServicesList { get; } = new();

    private Visibility _acerServicesListVisibility = Visibility.Collapsed;

    public Visibility AcerServicesListVisibility
    {
        get => _acerServicesListVisibility;
        set => SetProperty(ref _acerServicesListVisibility, value);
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

    public ICommand ToggleAcerServicesCommand { get; private set; } = null!;
    public ICommand KillAcerServiceCommand { get; private set; } = null!;
    public ICommand OpenLogsFolderCommand { get; private set; } = null!;
    public ICommand CopyDiagnosticsCommand { get; private set; } = null!;
    public ICommand ReportIssueCommand { get; private set; } = null!;
    public ICommand RunEcProbeCommand { get; private set; } = null!;

    private void InitializeServices()
    {
        RunEcProbeCommand = new RelayCommand(async _ =>
        {
            try
            {
                ShowGpuAlert(
                    GpuAlertLevel.Info,
                    "EC Probe Running",
                    "Fingerprinting Acer EC registers and firmware methods. This read-only probe takes a few seconds...",
                    "M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2Z");

                var result = await Nitrous.Diagnostics.EcProbe.RunAsync();

                ShowGpuAlert(
                    GpuAlertLevel.Info,
                    "EC Probe Complete",
                    $"EC probe finished with {result.ErrorCount} non-fatal error(s). Results saved to ec-probe folder.",
                    "M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2Z");
            }
            catch (Exception ex)
            {
                LogManager.Warn($"EC probe failed: {ex.Message}", "DashboardVM");
                ShowGpuAlert(
                    GpuAlertLevel.Warning,
                    "EC Probe Error",
                    $"Failed to complete EC probe: {ex.Message}",
                    "M12,2L1,21H23L12,2M12,6L19.53,19H4.47L12,6M11,10V14H13V10H11M11,16V18H13V16H11Z");
            }
        });
        ReportIssueCommand = new RelayCommand(_ =>
        {
            try
            {
                string dump = LogManager.ExportSystemDiagnostics();
                SafeSetClipboardText(dump);

                string repoUrl = "https://github.com/AtvouzX/nitrous_fork/issues/new";
                string version = $"v{UpdateManager.CurrentVersion}";
                string model = SystemInfoManager.GetSystemModel();

                string query = $"?template=bug_report.yml" +
                               $"&version={Uri.EscapeDataString(version)}" +
                               $"&laptop-model={Uri.EscapeDataString(model)}";

                string issueUrl = $"{repoUrl}{query}";

                Process.Start(new ProcessStartInfo(issueUrl) { UseShellExecute = true });

                ShowGpuAlert(
                    GpuAlertLevel.Info,
                    "Issue Form Opened",
                    "GitHub issue form opened in your browser with hardware specs pre-filled. Complete diagnostics copied to clipboard!",
                    "M19,3H14.82C14.4,1.84 13.3,1 12,1C10.7,1 9.6,1.84 9.18,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5A2,2 0 0,0 19,3Z");
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to launch issue report: {ex.Message}", "DashboardVM");
            }
        });

        ToggleAcerServicesCommand = new RelayCommand(async _ =>
        {
            if (_isOperatingServices) return;
            _isOperatingServices = true;
            try
            {
                var summary = await Task.Run(AcerServiceManager.GetServiceSummary);
                if (summary.TotalFound == 0)
                {
                    AcerServicesActionText = "N/A";
                    return;
                }

                AcerServicesActionText = "PLEASE WAIT...";
                if (summary.RunningCount > 0)
                {
                    await AcerServiceManager.StopAndDisableAllAsync();
                }
                else
                {
                    await AcerServiceManager.RestoreAndStartAllAsync();
                }
                await RefreshAcerServicesAsync();
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Toggle Acer services failed: {ex.Message}", "DashboardVM");
            }
            finally
            {
                _isOperatingServices = false;
            }
        });

        KillAcerServiceCommand = new RelayCommand(async param =>
        {
            if (_isOperatingServices || param is not string serviceName) return;
            _isOperatingServices = true;
            try
            {
                await AcerServiceManager.StopAndDisableSingleAsync(serviceName);
                await RefreshAcerServicesAsync();
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Stop Acer service '{serviceName}' failed: {ex.Message}", "DashboardVM");
            }
            finally
            {
                _isOperatingServices = false;
            }
        });

        OpenLogsFolderCommand = new RelayCommand(_ =>
        {
            try
            {
                string logDir = LogManager.LogsDirectory;
                if (!Directory.Exists(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }
                string explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (!File.Exists(explorerPath))
                {
                    explorerPath = Path.Combine(Environment.SystemDirectory, "explorer.exe");
                }
                Process.Start(new ProcessStartInfo(explorerPath, logDir) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to open logs folder: {ex.Message}", "DashboardVM");
            }
        });

        CopyDiagnosticsCommand = new RelayCommand(_ =>
        {
            try
            {
                string dump = LogManager.ExportSystemDiagnostics();
                SafeSetClipboardText(dump);
                ShowGpuAlert(
                    GpuAlertLevel.Info,
                    "Diagnostics Copied",
                    "System diagnostic report has been copied to your clipboard.",
                    "M19,3H14.82C14.4,1.84 13.3,1 12,1C10.7,1 9.6,1.84 9.18,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5A2,2 0 0,0 19,3Z");
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to copy diagnostics: {ex.Message}", "DashboardVM");
            }
        });

        _ = RefreshBatteryHealthAsync();
        _ = RefreshAcerServicesAsync();
    }

    private static void SafeSetClipboardText(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                System.Threading.Thread.Sleep(50);
            }
            catch
            {
                break;
            }
        }
    }
    public async Task RefreshAcerServicesAsync()
    {
        var summary = await Task.Run(() => AcerServiceManager.GetServiceSummary());
        _ = Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (summary.TotalFound == 0)
            {
                AcerServicesStatusText = "No Acer services found.";
                AcerServicesActionText = "N/A";
                AcerServicesList.Clear();
                AcerServicesListVisibility = Visibility.Collapsed;
            }
            else
            {
                if (summary.RunningCount > 0)
                {
                    AcerServicesStatusText = $"{summary.RunningCount} OEM services running";
                    AcerServicesActionText = "STOP & DISABLE";
                }
                else
                {
                    AcerServicesStatusText = "All Acer services stopped & disabled";
                    AcerServicesActionText = "RESTORE";
                }

                var runningServices = summary.Services.Where(s => s.Status == System.ServiceProcess.ServiceControllerStatus.Running || s.Status == System.ServiceProcess.ServiceControllerStatus.StartPending).ToList();
                if (runningServices.Any())
                {
                    AcerServicesList.Clear();
                    foreach (var s in runningServices)
                    {
                        AcerServicesList.Add(s);
                    }
                    AcerServicesListVisibility = Visibility.Visible;
                }
                else
                {
                    AcerServicesList.Clear();
                    AcerServicesListVisibility = Visibility.Collapsed;
                }
            }
        });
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
