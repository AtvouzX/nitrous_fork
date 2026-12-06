using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Clipboard = System.Windows.Clipboard;

namespace Nitrous.Ui;

public partial class DashboardViewModel
{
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

    public ICommand OpenLogsFolderCommand { get; private set; } = null!;
    public ICommand CopyDiagnosticsCommand { get; private set; } = null!;
    public ICommand ReportIssueCommand { get; private set; } = null!;

    private void InitializeDiagnostics()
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
                Thread.Sleep(50);
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Clipboard SetText aborted: {ex.Message}", "DashboardVM");
                break;
            }
        }
    }
}
