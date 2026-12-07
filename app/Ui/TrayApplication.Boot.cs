using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Interop;
using Nitrous.Managers;

namespace Nitrous.Ui;

public partial class TrayApplication
{
    private void ScheduleDeferredTrayIconActivation()
    {
        // Defer Shell32 icon extraction and Shell_NotifyIcon until Explorer's Shell_TrayWnd exists
        _ = Task.Run(() =>
        {
            var token = _engineCts.Token;
            if (token.IsCancellationRequested || Volatile.Read(ref _cleanedUp) != 0) return;

            Icon? extractedIcon = null;
            try
            {
                extractedIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath);
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Could not extract app icon: {ex.Message}", "Tray");
            }

            WaitForShellTrayWindow(token: token);
            if (token.IsCancellationRequested || Volatile.Read(ref _cleanedUp) != 0 || _uiMarshal.IsDisposed || !_uiMarshal.IsHandleCreated)
            {
                extractedIcon?.Dispose();
                return;
            }

            try
            {
                _uiMarshal.BeginInvoke(() =>
                {
                    if (Volatile.Read(ref _cleanedUp) != 0 || token.IsCancellationRequested)
                    {
                        extractedIcon?.Dispose();
                        return;
                    }
                    if (extractedIcon != null)
                    {
                        trayIcon.Icon = extractedIcon;
                    }
                    trayIcon.Visible = true;
                });
            }
            catch (Exception ex)
            {
                extractedIcon?.Dispose();
                LogManager.Debug($"Deferred tray icon activation skipped: {ex.Message}", "Tray");
            }
        });
    }

    private void ScheduleDeferredUpdateCheck()
    {
        if (!UpdateManager.ShouldRunSilentUpdateCheckNow()) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var token = _engineCts.Token;
                await Task.Delay(TimeSpan.FromSeconds(60), token);
                if (token.IsCancellationRequested || Volatile.Read(ref _cleanedUp) != 0) return;
                if (!UpdateManager.ShouldRunSilentUpdateCheckNow()) return;

                await UpdateManager.CheckForUpdatesAsync(true, () => Exit(null, EventArgs.Empty));
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"Deferred update check disposed during shutdown: {ex.Message}", "Tray");
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Deferred update check failed: {ex.Message}", "Tray");
            }
        });
    }

    private void StartHardwareBootTask()
    {
        _ = Task.Run(async () =>
        {
            bool priorityRestored = false;
            try
            {
                var token = _engineCts.Token;
                if (!RunHardwareBootGate(
                    () => Program.WaitForHardwareSupport(maxAttempts: 10, retryDelayMs: 1000),
                    onSupported: () =>
                    {
                        try
                        {
                            if (Volatile.Read(ref _cleanedUp) == 0 && !token.IsCancellationRequested)
                            {
                                _backlightHotkeyWatcher = new BacklightHotkeyWatcher();
                                _backlightHotkeyWatcher.BacklightHotkeyPressed += (_, _) => OnHardwareBacklightHotkey();
                                _backlightHotkeyWatcher.Start();
                            }
                        }
                        catch (Exception ex)
                        {
                            LogManager.Debug($"Backlight hotkey watcher start failed: {ex.Message}", "Tray");
                        }
                        StartBackgroundEngine();
                    },
                    onUnsupported: () =>
                    {
                        LogManager.Warn("AcerGamingFunction hardware not detected. Nitrous engine shutting down.", "Program");
                        MarshalToUi(() => Exit(null, EventArgs.Empty));
                    },
                    token))
                {
                    return;
                }

                if (token.IsCancellationRequested || Volatile.Read(ref _cleanedUp) != 0) return;

                bool isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                if (ScenarioStore.IsEnabled && !ScenarioStore.IsSuspended)
                {
                    _wasOnAcPower = isOnline;
                    await ApplyScenarioAsync(ScenarioStore.GetActiveId(), "Boot");
                    ApplyNonScenarioPowerEffects(isOnline);
                }
                else
                {
                    ApplyPowerSettings(true);

                    if (ShouldApplyBootOc(isOnline))
                    {
                        var bootProfile = AcerWmiManager.ResolvePowerProfileRequest(
                            (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance));
                        await EnsureGpuManager().ApplyProfileOcAsync(bootProfile, isOnline);
                    }
                }

                LogManager.Info(
                    Program.FormatStartupSummary(
                        "Tray",
                        _trayReadyMs,
                        Program.GetElapsedSinceProcessStartMs(),
                        Program.GetElapsedSinceOsProcessStartMs()),
                    "Startup");

                Program.RestoreNormalPriority();
                priorityRestored = true;

                // One-time legacy IFEO cleanup, capability cache refresh, and startup task XML schema upgrade
                bool ecoSupported = AcerWmiManager.IsEcoModeSupported();
                bool turboSupported = AcerWmiManager.IsTurboModeSupported();
                if (SettingsManager.GetInt("IsEcoSupported", -1) != (ecoSupported ? 1 : 0))
                {
                    SettingsManager.Save("IsEcoSupported", ecoSupported ? 1 : 0);
                }
                if (SettingsManager.GetInt("IsTurboSupported", -1) != (turboSupported ? 1 : 0))
                {
                    SettingsManager.Save("IsTurboSupported", turboSupported ? 1 : 0);
                }
                NitroKeyManager.PurgeLegacyIfeoIntegrationIfNeeded();
                StartupManager.UpgradeStartupTaskIfNeeded(Environment.ProcessPath ?? Application.ExecutablePath);

                // Single post-boot working set trim after hardware setup settles
                await Task.Delay(2500, token);
                if (token.IsCancellationRequested || Volatile.Read(ref _cleanedUp) != 0) return;
                MemoryHelper.TrimWorkingSet();
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"Boot engine disposed during startup: {ex.Message}", "Tray");
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Hardware boot task failed: {ex.Message}", "Tray");
            }
            finally
            {
                if (!priorityRestored)
                {
                    Program.RestoreNormalPriority();
                }
            }
        });
    }

    internal static bool WaitForShellTrayWindow(
        Func<bool>? isShellReady = null,
        Action<int>? sleep = null,
        CancellationToken token = default,
        int maxAttempts = 50,
        int retryDelayMs = 200)
    {
        if (token.IsCancellationRequested) return false;
        var check = isShellReady ?? (() => User32.FindWindow("Shell_TrayWnd", null) != IntPtr.Zero);
        var wait = sleep ?? Thread.Sleep;
        int attempts = Math.Max(1, maxAttempts);

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            if (token.IsCancellationRequested) return false;
            if (check()) return true;
            if (attempt < attempts && retryDelayMs > 0)
            {
                wait(retryDelayMs);
            }
        }

        return false;
    }

    internal static bool RunHardwareBootGate(
        Func<bool> hardwareCheck,
        Action onSupported,
        Action onUnsupported,
        CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        bool supported = hardwareCheck();
        if (token.IsCancellationRequested) return false;
        if (supported)
        {
            onSupported();
            return true;
        }
        onUnsupported();
        return false;
    }

    internal static bool ShouldApplyBootOc(bool isOnline)
    {
        return isOnline && SettingsManager.GetInt("AutoApplyGpuClocks", 1) == 1;
    }
}
