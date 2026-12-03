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

    private string _reportBtnText = "REPORT";

    public string ReportBtnText
    {
        get => _reportBtnText;
        set => SetProperty(ref _reportBtnText, value);
    }

    private string _copyBtnText = "PROBE & COPY";

    public string CopyBtnText
    {
        get => _copyBtnText;
        set => SetProperty(ref _copyBtnText, value);
    }

    private bool _isCopyingDiagnostics;
    private CancellationTokenSource? _reportBtnResetCts;
    private CancellationTokenSource? _copyBtnResetCts;
    internal Func<Task<Nitrous.Diagnostics.EcProbeResult?>>? RunEcProbeOverrideForTesting { get; set; }
    internal Action<string>? ClipboardWriterForTesting { get; set; }

    public ICommand ToggleAcerServicesCommand { get; private set; } = null!;
    public ICommand KillAcerServiceCommand { get; private set; } = null!;
    public ICommand OpenLogsFolderCommand { get; private set; } = null!;
    public ICommand CopyDiagnosticsCommand { get; private set; } = null!;
    public ICommand ReportIssueCommand { get; private set; } = null!;

    private void InitializeServices()
    {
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
                FlashDebugButton(ref _reportBtnResetCts, v => ReportBtnText = v, "OPENED", "REPORT");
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

        CopyDiagnosticsCommand = new RelayCommand(async _ =>
        {
            if (_isCopyingDiagnostics) return;
            _isCopyingDiagnostics = true;
            _copyBtnResetCts?.Cancel();
            _copyBtnResetCts?.Dispose();
            _copyBtnResetCts = null;
            CopyBtnText = "PROBING...";
            try
            {
                Nitrous.Diagnostics.EcProbeResult? probeResult = null;
                try
                {
                    if (RunEcProbeOverrideForTesting is not null)
                        probeResult = await RunEcProbeOverrideForTesting();
                    else if (!IsTestHost())
                        probeResult = await Nitrous.Diagnostics.EcProbe.RunAsync();
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"EC probe failed: {ex.Message}", "DashboardVM");
                }

                string dump = LogManager.ExportSystemDiagnostics();
                if (probeResult is not null && !string.IsNullOrEmpty(probeResult.JsonPath) && File.Exists(probeResult.JsonPath))
                {
                    string rawJson = File.ReadAllText(probeResult.JsonPath).TrimEnd();
                    dump = $"{dump}{Environment.NewLine}<details>{Environment.NewLine}<summary>Raw EC Probe JSON</summary>{Environment.NewLine}{Environment.NewLine}```json{Environment.NewLine}{rawJson}{Environment.NewLine}```{Environment.NewLine}{Environment.NewLine}</details>{Environment.NewLine}";
                }

                if (ClipboardWriterForTesting is not null)
                    ClipboardWriterForTesting(dump);
                else
                    SafeSetClipboardText(dump);
                FlashDebugButton(ref _copyBtnResetCts, v => CopyBtnText = v, "COPIED", "PROBE & COPY");
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to copy diagnostics: {ex.Message}", "DashboardVM");
                FlashDebugButton(ref _copyBtnResetCts, v => CopyBtnText = v, "FAILED", "PROBE & COPY");
            }
            finally
            {
                _isCopyingDiagnostics = false;
            }
        });

        _ = RefreshBatteryHealthAsync();
        _ = RefreshAcerServicesAsync();
    }

    private void FlashDebugButton(ref CancellationTokenSource? slot, Action<string> setText, string activeText, string defaultText, int delayMs = 2000)
    {
        slot?.Cancel();
        slot?.Dispose();
        var cts = new CancellationTokenSource();
        slot = cts;
        setText(activeText);
        _ = ResetDebugButtonAfterDelayAsync(cts, setText, defaultText, delayMs);
    }

    private async Task ResetDebugButtonAfterDelayAsync(CancellationTokenSource cts, Action<string> setText, string defaultText, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs, cts.Token);
            if (!_disposed) setText(defaultText);
        }
        catch (OperationCanceledException)
        {
        }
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
