using System.Diagnostics;
using Microsoft.Win32;
using Nitrous.Enums;
using Nitrous.Hooks;
using Nitrous.Managers;
using Nitrous.Helpers;
using Nitrous.Interop;

namespace Nitrous.Ui;

public partial class TrayApplication : ApplicationContext
{
    private readonly NotifyIcon trayIcon;
    private readonly NitroKeyHook? _nitroHook;
    private NvidiaGpuManager? _gpuManager;

    private NvidiaGpuManager EnsureGpuManager() => _gpuManager ??= new NvidiaGpuManager();

    internal ContextMenuStrip? ContextMenu
    {
        get
        {
            EnsureContextMenuBuilt();
            return trayIcon?.ContextMenuStrip;
        }
    }

    internal NotifyIcon TrayIcon => trayIcon;
    internal bool IsOsdCreated => _osd != null;
    internal bool IsContextMenuBuilt => _contextMenuBuilt;
    private bool? _wasOnAcPower = null;

    internal bool? WasOnAcPower
    {
        get => _wasOnAcPower;
        set => _wasOnAcPower = value;
    }

    private bool _wasGpuAwake;

    internal bool WasGpuAwake
    {
        get => _wasGpuAwake;
        set => _wasGpuAwake = value;
    }

    internal PowerProfile? LastOsdProfile { get; set; }
    internal (LockKeyKind Key, bool IsOn)? LastOsdLockKey { get; set; }
    private int _powerEventId = 0;

    private CancellationTokenSource _engineCts = new CancellationTokenSource();
    private int _lastAppliedCpuSpeed = -1;
    private int _lastAppliedGpuSpeed = -1;
    private RegisteredWaitHandle? _settingsSyncReg;
    private EventWaitHandle? _settingsSyncEvent;

    private readonly GlobalHotkeyManager _hotkeys = new();
    private readonly Control _uiMarshal = new();
    private OsdForm? _osd;
    private bool _contextMenuBuilt;
    private double _trayReadyMs;
    private BacklightHotkeyWatcher? _backlightHotkeyWatcher;
    private readonly object _backlightLock = new();
    private volatile bool _hardwareBootReady;
    private string _lastCyclePowerHotkey = string.Empty;
    private KeyboardBacklightLevel? _lastSyncedBacklightLevel;
    private bool? _lastSyncedBacklightTimeout;
    private string _lastDashboardHotkey = string.Empty;

    internal void SetHardwareBootReadyForTesting(bool ready) => _hardwareBootReady = ready;

    private const int HK_CYCLE_POWER = 1;
    private const int HK_DASHBOARD = 99;

    private static Font? _boldMenuFont;
    private static Font GetBoldMenuFont() => _boldMenuFont ??= new Font(Control.DefaultFont, FontStyle.Bold);

    public static TrayApplication? Instance { get; private set; }

    private static int _exitResetExecuted = 0;

    internal static bool TriggerExitFanReset()
    {
        if (SettingsManager.Get("ResetFansOnExit", 1) != 1) return false;
        if (Interlocked.Exchange(ref _exitResetExecuted, 1) == 1) return false;

        return AcerWmiManager.ResetFansToAutoSync();
    }

    internal static void ResetExitFlagForTesting()
    {
        Interlocked.Exchange(ref _exitResetExecuted, 0);
    }

    public TrayApplication()
    {
        Instance = this;

        // Zero-GDI hidden control handle for instant background-to-UI marshalling
        _ = _uiMarshal.Handle;

        bool isTestHost = IsTestHost();
        if (!isTestHost)
        {
            // Install keyboard hook FIRST so Caps/Num Lock OSD and Nitro key respond immediately
            _nitroHook = new NitroKeyHook();
            _nitroHook.NitroKeyPressed += (s, e) => ShowDashboard();
            _nitroHook.LockKeyTrackingEnabled = SettingsManager.Get("LockKeyOsdEnabled", 0) == 1;
            _nitroHook.LockKeyToggled += (_, e) => TriggerLockKeyOsd(e.Key, e.IsOn);
        }

        trayIcon = new NotifyIcon { Icon = SystemIcons.Shield, Visible = false, Text = "Nitrous" };
        trayIcon.MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Right) EnsureContextMenuBuilt();
        };
        trayIcon.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowDashboard();
        };

        if (isTestHost)
        {
            _hardwareBootReady = true;
            try
            {
                trayIcon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Shield;
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Could not extract app icon: {ex.Message}", "Tray");
            }
            trayIcon.Visible = true;
            return;
        }

        LogManager.Info("TrayApplication initializing background engine...", "Tray");
        SystemEvents.PowerModeChanged += OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionEnding += OnSessionEnding;

        ScheduleDeferredTrayIconActivation();

        try
        {
            _settingsSyncEvent =
                new EventWaitHandle(false, EventResetMode.AutoReset, Program.UiToTraySettingsEventName);
            _settingsSyncReg = ThreadPool.RegisterWaitForSingleObject(_settingsSyncEvent, (state, timedOut) =>
            {
                LogManager.SyncSettings();
                ReloadHotkeysIfChanged();
                SyncBacklightSettingsIfChanged();
                ReloadScenariosIfChanged();
                SyncLockKeyOsdSetting();
            }, null, Timeout.Infinite, false);
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Failed to register settings sync listener in Tray: {ex.Message}", "Tray");
        }

        ScheduleDeferredUpdateCheck();

        _hotkeys.HotkeyPressed += OnCustomHotkeyPressed;
        ReloadHotkeys();
        InitializeScenarioSyncBaselines();
        StartScenarioWatcher();

        int savedBacklight = SettingsManager.GetInt("KeyboardBacklightLevel", (int)KeyboardBacklightLevel.Level2);
        _lastSyncedBacklightLevel = Enum.IsDefined(typeof(KeyboardBacklightLevel), savedBacklight)
            ? (KeyboardBacklightLevel)savedBacklight
            : KeyboardBacklightLevel.Level2;
        _lastSyncedBacklightTimeout = SettingsManager.Get("KeyboardBacklightTimeout", true);

        _trayReadyMs = Program.GetElapsedSinceProcessStartMs();

        StartHardwareBootTask();
    }

    private OsdForm EnsureOsd()
    {
        if (_osd == null || _osd.IsDisposed)
        {
            _osd = new OsdForm();
            _ = _osd.Handle;
        }
        return _osd;
    }

    private void MarshalToUi(Action action)
    {
        if (Volatile.Read(ref _cleanedUp) != 0 || _uiMarshal.IsDisposed || !_uiMarshal.IsHandleCreated) return;

        if (_uiMarshal.InvokeRequired)
        {
            try
            {
                _uiMarshal.BeginInvoke(action);
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Tray UI marshal failed: {ex.Message}", "Tray");
            }
            return;
        }

        action();
    }


    private void ShowDashboard()
    {
        try
        {
            User32.AllowSetForegroundWindow(User32.ASFW_ANY);
        }
        catch (Exception ex)
        {
            LogManager.Debug($"AllowSetForegroundWindow failed: {ex.Message}", "Tray");
        }

        // 1. Fast signal: If a dashboard process is already running and listening, signal it to restore/activate
        try
        {
            if (EventWaitHandle.TryOpenExisting(Program.DashboardEventName, out var showEvent))
            {
                using (showEvent)
                {
                    showEvent.Set();
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"DashboardEvent signal check failed: {ex.Message}", "Tray");
        }

        // 2. Mutex check: If a dashboard is in the middle of launching, avoid spawning a duplicate
        try
        {
            if (Mutex.TryOpenExisting(Program.DashboardMutexName, out var uiMutex))
            {
                using (uiMutex)
                {
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Dashboard mutex check failed: {ex.Message}", "Tray");
        }

        // 3. Fallback Win32 check by window title
        IntPtr existingHwnd = User32.FindWindow(null, "Nitrous Dashboard");
        if (existingHwnd != IntPtr.Zero)
        {
            User32.ShowWindow(existingHwnd, User32.SW_RESTORE);
            User32.SetForegroundWindow(existingHwnd);
            return;
        }

        // 4. If no UI process is running, start a new one
        var uiProc = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--ui") { UseShellExecute = true });
        if (uiProc != null)
        {
            try
            {
                uiProc.EnableRaisingEvents = true;
                uiProc.Exited += (s, e) =>
                {
                    try
                    {
                        uiProc.Dispose();
                    }
                    catch
                    {
                    }

                    MemoryHelper.TrimWorkingSet();
                };
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Failed configuring dashboard process exit handler: {ex.Message}", "Tray");
            }
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        DisplayManager.InvalidateRefreshRateCache();
    }

    private static void ApplyNonScenarioPowerEffects(bool isOnline)
    {
        if (SettingsManager.Get("ManageCpuPower", 0) != 1)
        {
            _ = CpuPowerManager.RestoreDefaultsAsync(isOnline);
        }

        var refreshMode = (RefreshProfile)SettingsManager.Get("RefreshMode", (int)RefreshProfile.Auto);
        DisplayManager.ApplyRefreshProfile(refreshMode, isOnline);
    }

    private async void OnPowerStateChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) return;

        try
        {
            int eventId = Interlocked.Increment(ref _powerEventId);
            await Task.Delay(3500, _engineCts.Token);
            if (eventId != Volatile.Read(ref _powerEventId) || Volatile.Read(ref _cleanedUp) != 0 || !_hardwareBootReady) return;

            if (ScenarioStore.IsEnabled && !ScenarioStore.IsSuspended)
            {
                bool isOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                if (_wasOnAcPower.HasValue && _wasOnAcPower.Value == isOnline) return;
                _wasOnAcPower = isOnline;

                await ApplyScenarioAsync(ScenarioStore.GetActiveId(), "PowerChange");
                ApplyNonScenarioPowerEffects(isOnline);
            }
            else
            {
                ApplyPowerSettings(false);
            }

            // Defer aggressive working set trimming until after OSD display & fade animations finish
            _ = Task.Delay(4000, _engineCts.Token)
                .ContinueWith(_ => MemoryHelper.TrimWorkingSet(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException ex)
        {
            LogManager.Debug($"Power state transition skipped after dispose: {ex.Message}", "Tray");
        }
        catch (Exception ex)
        {
            LogManager.Warn($"OnPowerStateChanged failed: {ex.Message}", "Tray");
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        LogManager.Info($"Session ending (Reason: {e.Reason}). Triggering fan reset to Auto.", "Tray");
        TriggerExitFanReset();
    }

    internal void ApplyPowerSettings(bool isStartup = false, bool? isOnlineOverride = null)
    {
        bool isOnline = isOnlineOverride ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);

        if (!isStartup && _wasOnAcPower.HasValue && _wasOnAcPower.Value == isOnline) return;
        _wasOnAcPower = isOnline;

        // Check for hardware drift on AC/DC transition (external writer: NitroSense / BIOS)
        var detectedMode = AcerWmiManager.GetActivePowerMode();
        var storedMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        string currentAcDcKey = isOnline ? "LastAcPowerMode" : "LastDcPowerMode";

        if (HardwareSafetyPolicy.HasDrift(detectedMode, storedMode))
        {
            var driftedMode = HardwareSafetyPolicy.ResolveDrift(detectedMode, storedMode);
            LogManager.Info($"Hardware power mode drift detected on AC/DC transition: {storedMode} -> {driftedMode}", "Tray");
            SettingsManager.Save("LastPowerMode", (int)driftedMode);
            SettingsManager.Save(currentAcDcKey, (int)driftedMode);
            TriggerProfileOsd(driftedMode);
        }

        if (SettingsManager.Get("AutoSwitch", 0) == 1)
        {
            var previousMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
            string keyMode = isOnline ? "LastAcPowerMode" : "LastDcPowerMode";
            var activeMode = (PowerProfile)SettingsManager.Get(keyMode,
                (int)(isOnline ? PowerProfile.Performance : PowerProfile.Quiet));
            activeMode = AcerWmiManager.ResolvePowerProfileRequest(activeMode);

            SettingsManager.Save("LastPowerMode", (int)activeMode);

            string keyFan = isOnline ? "LastAcFanMode" : "LastDcFanMode";
            var activeFan = Enum.TryParse(SettingsManager.Get(keyFan, "Auto"), out FanProfile f) ? f : FanProfile.Auto;

            // The firmware owns the fans in Quiet/Turbo/Eco; never re-assert a stored
            // manual fan mode there or the saved state drifts from the EC.
            if (!AcerWmiManager.IsFanControlAllowed())
            {
                activeFan = FanProfile.Auto;
            }

            if (activeFan == FanProfile.Medium)
                _ = AcerWmiManager.ApplyPowerProfileAsync(activeMode,
                    SettingsManager.Get("CustomFanSpeedCpu", 50),
                    SettingsManager.Get("CustomFanSpeedGpu", 50));
            else
            {
                _ = ApplyPowerAndFanSequentiallyAsync(activeMode, activeFan);
            }

            SettingsManager.Save("LastFanMode", activeFan.ToString());

            if (!isStartup && activeMode != previousMode)
            {
                TriggerProfileOsd(activeMode);
            }
        }

        var savedMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var currentProfile = AcerWmiManager.ResolvePowerProfileRequest(savedMode);
        if (currentProfile != savedMode)
        {
            LogManager.Warn($"{savedMode} downgraded to {currentProfile}: AC power or charge level not met", "Tray");
            SettingsManager.Save("LastPowerMode", (int)currentProfile);
        }

        // Apply CPU Power Management
        if (SettingsManager.Get("ManageCpuPower", 0) == 1)
        {
            _ = CpuPowerManager.ApplyProfileLimitsAsync(currentProfile, isOnline);
        }
        else
        {
            _ = CpuPowerManager.RestoreDefaultsAsync(isOnline);
        }

        var refreshMode = (RefreshProfile)SettingsManager.Get("RefreshMode", (int)RefreshProfile.Auto);
        DisplayManager.ApplyRefreshProfile(refreshMode, isOnline);

        _ = EnsureGpuManager().ApplyProfileOcAsync(
            currentProfile,
            isOnline,
            applyClockOffsets: !isStartup || ShouldApplyBootOc(isOnline));
    }

    private static async Task ApplyPowerAndFanSequentiallyAsync(PowerProfile activeMode, FanProfile activeFan)
    {
        try
        {
            await AcerWmiManager.ApplyPowerProfileAsync(activeMode).ConfigureAwait(false);
            if (AcerWmiManager.IsFanControlAllowed())
            {
                await AcerWmiManager.SetFansAsync(activeFan).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Sequential power/fan restore failed: {ex.Message}", "Tray");
        }
    }


    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CleanupResources();
        }

        base.Dispose(disposing);
    }

    private int _cleanedUp;

    private void CleanupResources()
    {
        if (Interlocked.Exchange(ref _cleanedUp, 1) != 0) return;

        // 0. Synchronously reset fan speeds to Auto before disposing resources
        TriggerExitFanReset();

        // 1. Cancel background loops and unhook events
        SystemEvents.SessionSwitch -= OnScenarioSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        _settingsSyncReg?.Unregister(null);
        _settingsSyncEvent?.Dispose();
        _backlightHotkeyWatcher?.Dispose();
        _backlightHotkeyWatcher = null;
        _foregroundWatcher?.Dispose();
        _foregroundWatcher = null;
        ClearSyncState();
        lock (_syncStateLock)
        {
            _scenarioDebounceTimer?.Dispose();
            _scenarioDebounceTimer = null;
            _appExitTimer?.Dispose();
            _appExitTimer = null;
        }
        _engineCts.Cancel();
        _nitroHook?.Dispose();

        // 2. Hide and dispose tray icon to prevent ghost icons
        trayIcon.Visible = false;
        trayIcon.ContextMenuStrip?.Dispose();
        trayIcon.Dispose();
        _osd?.Dispose();
        _osd = null;
        _uiMarshal.Dispose();
        _gpuManager?.Dispose();
        _gpuManager = null;
        _engineCts.Dispose();
        _scenarioApplyGate.Dispose();
        _hotkeys.Dispose();
        Instance = null;

        if (!IsTestHost())
        {
            // 3. Kill any open Dashboard UI processes BEFORE spawning a new one
            try
            {
                using var currentProcess = Process.GetCurrentProcess();
                string pName = currentProcess.ProcessName;
                int currentId = currentProcess.Id;
                int currentSessionId = currentProcess.SessionId;

                var processes = Process.GetProcessesByName(pName);
                foreach (var p in processes)
                {
                    using (p)
                    {
                        if (p.Id != currentId && p.SessionId == currentSessionId)
                        {
                            try
                            {
                                p.Kill();
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }
    }

    private static bool IsTestHost()
    {
        string procName = Process.GetCurrentProcess().ProcessName;
        return procName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
               procName.Contains("vstest", StringComparison.OrdinalIgnoreCase);
    }

    private void Restart(object? sender, EventArgs e)
    {
        CleanupResources();
        Program.ReleaseAppMutex();
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--restart") { UseShellExecute = true });
        Application.Exit();
    }

    private void Exit(object? sender, EventArgs e)
    {
        LogManager.Info("TrayApplication exit requested", "Tray");
        CleanupResources();
        Application.Exit();
    }
}
