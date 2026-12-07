using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nitrous.Enums;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Application = System.Windows.Application;

namespace Nitrous.Ui;

public partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly ActionDebouncer _fanDebouncer = new ActionDebouncer();
    private readonly NvidiaGpuManager _gpuManager;
    private CancellationTokenSource? _pollingCts;
    private PerformanceCounter? _cpuUsageCounter;

    internal PerformanceCounter? CpuUsageCounter => _cpuUsageCounter;
    internal void SetCpuUsageCounterForTesting(PerformanceCounter? counter) => _cpuUsageCounter = counter;

    public bool IsPollingActive
    {
        get
        {
            var cts = _pollingCts;
            return cts != null && !cts.IsCancellationRequested;
        }
    }

    private bool _chargeLimit;

    public bool ChargeLimit
    {
        get => _chargeLimit;
        set
        {
            if (SetProperty(ref _chargeLimit, value))
            {
                SettingsManager.Save("ChargeLimit", value ? 1 : 0);
                _ = BatteryManager.SetChargeLimitAsync(value);
            }
        }
    }

    private bool _autoSwitch;

    public bool AutoSwitch
    {
        get => _autoSwitch;
        set
        {
            if (SetProperty(ref _autoSwitch, value))
                SettingsManager.Save("AutoSwitch", value ? 1 : 0);
        }
    }

    private bool _refreshAutoSwitch;

    public bool RefreshAutoSwitch
    {
        get => _refreshAutoSwitch;
        set
        {
            if (SetProperty(ref _refreshAutoSwitch, value))
                SettingsManager.Save("RefreshAutoSwitch", value ? 1 : 0);
        }
    }

    private bool? _startupTaskState;

    public bool RunOnStartup
    {
        get => _startupTaskState == true;
        set
        {
            if (_startupTaskState != value)
            {
                _startupTaskState = value;
                StartupManager.ToggleStartupTask(value, Environment.ProcessPath ?? "");
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowLockKeyOsdAutostartAdvisory));
            }
        }
    }

    internal void SetStartupTaskStateForTesting(bool? state)
    {
        _startupTaskState = state;
        OnPropertyChanged(nameof(RunOnStartup));
        OnPropertyChanged(nameof(ShowLockKeyOsdAutostartAdvisory));
    }

    private bool _isDebuggingEnabled;

    public Visibility DebugActionsVisibility => IsDebuggingEnabled ? Visibility.Visible : Visibility.Collapsed;

    public bool IsDebuggingEnabled
    {
        get => _isDebuggingEnabled;
        set
        {
            if (SetProperty(ref _isDebuggingEnabled, value))
            {
                SettingsManager.Save("Debugging", value);
                SettingsManager.Save("DebugLogging", value);
                LogManager.IsDebugEnabled = value;
                LogManager.Info($"Debugging mode toggled: {value}", "DashboardVM");
                OnPropertyChanged(nameof(DebugActionsVisibility));
            }
        }
    }

    private volatile bool _disposed;
    private volatile bool _userMutatedPowerOrGpu;
    private int _startupTaskCheckStarted;
    private int _deferredHardwareSyncStarted;
    private readonly CancellationTokenSource _lifecycleCts = new();

    public DashboardViewModel() : this(new NvidiaGpuManager())
    {
    }

    internal DashboardViewModel(NvidiaGpuManager gpuManager)
    {
        _gpuManager = gpuManager;

        // Initialize sub-domain states and commands
        InitializeFansAndProfiles();
        InitializeGpuTuning();
        InitializeServices();
        InitializeDiagnostics();

        _autoApplyGpuClocks = SettingsManager.Get("AutoApplyGpuClocks", 1) == 1;

        // Initialize Settings State
        _chargeLimit = SettingsManager.Get("ChargeLimit", 0) == 1;
        _autoSwitch = SettingsManager.Get("AutoSwitch", 0) == 1;
        _refreshAutoSwitch = SettingsManager.Get("RefreshAutoSwitch", 0) == 1;
        _isDebuggingEnabled = SettingsManager.Get("Debugging", SettingsManager.Get("DebugLogging", false));
        LogManager.IsDebugEnabled = _isDebuggingEnabled;

        // Fast load cached profile to prevent UI blocking
        ActivePowerProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

        // Fast load cached or query Turbo support immediately to prevent UI flicker
        int cachedTurbo = SettingsManager.Get("IsTurboSupported", -1);
        if (cachedTurbo != -1)
        {
            _isTurboSupported = cachedTurbo == 1;
        }
        else
        {
            bool isTurbo = AcerWmiManager.IsTurboModeSupported();
            _isTurboSupported = isTurbo;
            SettingsManager.Save("IsTurboSupported", isTurbo ? 1 : 0);
        }

        int cachedEco = SettingsManager.Get("IsEcoSupported", -1);
        if (cachedEco != -1)
        {
            _isEcoSupported = cachedEco == 1;
        }
        else
        {
            bool isEco = AcerWmiManager.IsEcoModeSupported();
            _isEcoSupported = isEco;
            SettingsManager.Save("IsEcoSupported", isEco ? 1 : 0);
        }

        if (!_isTurboSupported && ActivePowerProfile == PowerProfile.Turbo)
        {
            ActivePowerProfile = PowerProfile.Performance;
        }

        if (!_isEcoSupported && ActivePowerProfile == PowerProfile.Eco)
        {
            ActivePowerProfile = PowerProfile.Balanced;
        }

        UpdateBatteryBadge();
        RefreshPowerModeAvailability();
        InitializeGpuTelemetryState();
        InitializeScenarios(); // after Turbo support resolution for mode list gating

        StartTelemetryPolling();
    }

    internal void StartDeferredHardwareSync(Action? customSync = null)
    {
        if (IsTestHost() && customSync == null) return;
        if (Interlocked.CompareExchange(ref _deferredHardwareSyncStarted, 1, 0) != 0) return;

        var startupToken = _lifecycleCts.Token;
        Task.Run(() =>
        {
            if (startupToken.IsCancellationRequested || _disposed) return;

            if (customSync != null)
            {
                customSync();
                return;
            }

            var actualMode = AcerWmiManager.GetActivePowerMode();
            bool isTurbo = AcerWmiManager.IsTurboModeSupported();
            bool isEco = AcerWmiManager.IsEcoModeSupported();

            int core = 0, memory = 0;
            bool hasClocks = false;
            if (NvidiaGpuManager.IsGpuAwake())
            {
                hasClocks = _gpuManager.IsValid && _gpuManager.GetClocks(out core, out memory);
            }

            if (!hasClocks)
            {
                var (fallbackCore, fallbackMemory) = _gpuManager.ResolveProfileOffsets(ActivePowerProfile);
                core = fallbackCore;
                memory = fallbackMemory;
                hasClocks = true;
            }

            if (startupToken.IsCancellationRequested || _disposed) return;

            // Push fast results back to the UI thread asynchronously
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (startupToken.IsCancellationRequested || _disposed) return;

                if (!_userMutatedPowerOrGpu && actualMode.HasValue)
                {
                    ActivePowerProfile = actualMode.Value;
                }

                if (IsTurboSupported != isTurbo)
                {
                    IsTurboSupported = isTurbo;
                    SettingsManager.Save("IsTurboSupported", isTurbo ? 1 : 0);
                }

                if (IsEcoSupported != isEco)
                {
                    IsEcoSupported = isEco;
                    SettingsManager.Save("IsEcoSupported", isEco ? 1 : 0);
                }

                if (!_userMutatedPowerOrGpu)
                {
                    if (!isTurbo && ActivePowerProfile == PowerProfile.Turbo)
                    {
                        ActivePowerProfile = PowerProfile.Performance;
                    }

                    if (!isEco && ActivePowerProfile == PowerProfile.Eco)
                    {
                        ActivePowerProfile = PowerProfile.Balanced;
                    }
                }

                if (!_userMutatedPowerOrGpu && hasClocks)
                {
                    GpuCoreOffset = _gpuManager.ClampCoreOffset(core);
                    GpuMemoryOffset = _gpuManager.ClampMemoryOffset(memory);
                }
            });

            if (startupToken.IsCancellationRequested || _disposed) return;

            try
            {
                // Use 'Processor Information' and '% Processor Utility' to match Task Manager.
                // This is notoriously slow on first access and must NOT be on the UI thread!
                var counter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                if (_disposed || startupToken.IsCancellationRequested)
                {
                    counter.Dispose();
                }
                else
                {
                    _cpuUsageCounter = counter;
                }
            }
            catch (Exception ex)
            {
                LogManager.Debug($"PerformanceCounter init failed: {ex.Message}", "DashboardVM");
            }
        }, startupToken);
    }

    internal void EnsureStartupTaskCheckedAsync(Func<bool>? checkProbe = null)
    {
        if (IsTestHost() && checkProbe == null) return;
        if (Interlocked.CompareExchange(ref _startupTaskCheckStarted, 1, 0) != 0) return;

        var token = _lifecycleCts.Token;
        Task.Run(() =>
        {
            if (token.IsCancellationRequested || _disposed) return;

            bool isTaskEnabled = (checkProbe ?? StartupManager.CheckStartupTask)();
            if (token.IsCancellationRequested || _disposed) return;

            void Apply()
            {
                if (token.IsCancellationRequested || _disposed) return;
                if (_startupTaskState == null)
                {
                    _startupTaskState = isTaskEnabled;
                    OnPropertyChanged(nameof(RunOnStartup));
                    OnPropertyChanged(nameof(ShowLockKeyOsdAutostartAdvisory));
                }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished && dispatcher.Thread.IsAlive)
            {
                dispatcher.InvokeAsync(Apply);
            }
            else
            {
                Apply();
            }
        }, token);
    }

    private void InitializeGpuTelemetryState()
    {
        bool isAwake = !IsTestHost() && NvidiaGpuManager.IsGpuAwake();
        _wasGpuAwake = isAwake;
        _gpuSleepHoldTicks = 0;
        if (isAwake)
        {
            _isGpuUiAsleep = false;
            _gpuSleepOverlayVisibility = Visibility.Collapsed;
            _gpuUsageText = "--%";
            _gpuGraphOpacity = 1.0;
        }
        else
        {
            _isGpuUiAsleep = true;
            _gpuSleepOverlayVisibility = Visibility.Visible;
            _gpuUsageText = "Sleep";
            _gpuGraphOpacity = 0.3;
            ClearDeepTelemetryUI();
        }
    }

    public void PausePolling()
    {
        var oldCts = Interlocked.Exchange(ref _pollingCts, null);
        if (oldCts != null)
        {
            try { oldCts.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"Polling CTS already disposed on PausePolling: {ex.Message}", "DashboardVM");
            }
            oldCts.Dispose();
        }
    }

    public void ResumePolling() => ResumePollingInternal(null);

    internal void ResumePollingInternal(bool? isGpuAwakeOverride)
    {
        bool isGpuAwake = isGpuAwakeOverride ?? (!IsTestHost() && NvidiaGpuManager.IsGpuAwake());
        _wasGpuAwake = isGpuAwake;
        _gpuSleepHoldTicks = 0;
        if (!isGpuAwake)
        {
            _isGpuUiAsleep = true;
            _gpuSleepOverlayVisibility = Visibility.Visible;
            _gpuUsageText = "Sleep";
            _gpuGraphOpacity = 0.3;
            ClearDeepTelemetryUI();
            OnPropertyChanged(nameof(GpuSleepOverlayVisibility));
            OnPropertyChanged(nameof(GpuUsageText));
            OnPropertyChanged(nameof(GpuGraphOpacity));
        }
        else
        {
            _gpuSleepOverlayVisibility = Visibility.Collapsed;
            _gpuGraphOpacity = 1.0;
            if (_isGpuUiAsleep || string.Equals(GpuUsageText, "Sleep", StringComparison.OrdinalIgnoreCase))
                GpuUsageText = "--%";
            _isGpuUiAsleep = false;
            OnPropertyChanged(nameof(GpuSleepOverlayVisibility));
            OnPropertyChanged(nameof(GpuUsageText));
            OnPropertyChanged(nameof(GpuGraphOpacity));
        }

        StartTelemetryPolling();
    }

    public void SyncSettings()
    {
        ReloadScenarios();

        int cachedTurbo = SettingsManager.Get("IsTurboSupported", -1);
        if (cachedTurbo != -1 && IsTurboSupported != (cachedTurbo == 1))
        {
            IsTurboSupported = cachedTurbo == 1;
        }

        int cachedEco = SettingsManager.Get("IsEcoSupported", -1);
        if (cachedEco != -1 && IsEcoSupported != (cachedEco == 1))
        {
            IsEcoSupported = cachedEco == 1;
        }

        var newPowerProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        if (!_isTurboSupported && newPowerProfile == PowerProfile.Turbo)
        {
            newPowerProfile = PowerProfile.Performance;
        }

        if (!_isEcoSupported && newPowerProfile == PowerProfile.Eco)
        {
            newPowerProfile = PowerProfile.Balanced;
        }

        if (_activePowerProfile != newPowerProfile)
        {
            _activePowerProfile = newPowerProfile;
            OnPropertyChanged(nameof(ActivePowerProfile));
            OnPropertyChanged(nameof(IsEcoSelected));
            OnPropertyChanged(nameof(IsQuietSelected));

            var (syncedCore, syncedMemory) = _gpuManager.ResolveProfileOffsets(newPowerProfile);
            GpuCoreOffset = syncedCore;
            GpuMemoryOffset = syncedMemory;
        }

        // Expert Mode or the active mode may have changed behind our back.
        OnPropertyChanged(nameof(IsFanControlLocked));
        OnPropertyChanged(nameof(IsFanControlEnabled));
        OnPropertyChanged(nameof(FanLockVisibility));
        OnPropertyChanged(nameof(FanLockText));
        OnPropertyChanged(nameof(IsManualSliderEnabled));
        OnPropertyChanged(nameof(FanReadViewVisibility));
        OnPropertyChanged(nameof(FanWriteViewVisibility));
        RefreshPowerModeAvailability();
        RefreshWhisperState();
        SyncLockKeyOsdState();

        var activeFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile f)
            ? f
            : FanProfile.Auto;
        SyncActiveFanMode(activeFan);

        var newUnified = SettingsManager.Get("UnifiedFans", 0) == 1;
        if (_isUnifiedFans != newUnified)
        {
            _isUnifiedFans = newUnified;
            OnPropertyChanged(nameof(IsUnifiedFans));
        }

        var newCpu = Math.Clamp(SettingsManager.Get("CustomFanSpeedCpu", 50), 0, 100);
        if (_cpuFanSpeed != newCpu)
        {
            _cpuFanSpeed = newCpu;
            OnPropertyChanged(nameof(CpuFanSpeed));
        }

        var newGpu = _isUnifiedFans ? newCpu : Math.Clamp(SettingsManager.Get("CustomFanSpeedGpu", 50), 0, 100);
        if (_gpuFanSpeed != newGpu)
        {
            _gpuFanSpeed = newGpu;
            OnPropertyChanged(nameof(GpuFanSpeed));
        }

        var newCurve = SettingsManager.Get("IsCurveModeEnabled", 0) == 1;
        if (_isCurveModeEnabled != newCurve)
        {
            _isCurveModeEnabled = newCurve;
            OnPropertyChanged(nameof(IsCurveModeEnabled));
            OnPropertyChanged(nameof(IsManualSliderEnabled));
            OnPropertyChanged(nameof(FanReadViewVisibility));
            OnPropertyChanged(nameof(FanWriteViewVisibility));
            OnPropertyChanged(nameof(CustomFanHeaderText));
            OnPropertyChanged(nameof(CustomFanHeaderColor));
            OnPropertyChanged(nameof(FanModeSubtext));
            OnPropertyChanged(nameof(FanModeSubtextColor));
            OnPropertyChanged(nameof(SliderDisabledTooltip));
        }

        var newRefresh = (RefreshProfile)SettingsManager.Get("RefreshMode", (int)RefreshProfile.Auto);
        if (_activeRefreshProfile != newRefresh)
        {
            _activeRefreshProfile = newRefresh;
            OnPropertyChanged(nameof(ActiveRefreshProfile));
            OnPropertyChanged(nameof(RefreshBadgeText));
        }

        var newManageCpu = SettingsManager.Get("ManageCpuPower", 0) == 1;
        if (_manageCpuPower != newManageCpu)
        {
            _manageCpuPower = newManageCpu;
            OnPropertyChanged(nameof(ManageCpuPower));
        }

        var newCharge = SettingsManager.Get("ChargeLimit", 0) == 1;
        if (_chargeLimit != newCharge)
        {
            _chargeLimit = newCharge;
            OnPropertyChanged(nameof(ChargeLimit));
        }

        var newAuto = SettingsManager.Get("AutoSwitch", 0) == 1;
        if (_autoSwitch != newAuto)
        {
            _autoSwitch = newAuto;
            OnPropertyChanged(nameof(AutoSwitch));
        }

        var newRefAuto = SettingsManager.Get("RefreshAutoSwitch", 0) == 1;
        if (_refreshAutoSwitch != newRefAuto)
        {
            _refreshAutoSwitch = newRefAuto;
            OnPropertyChanged(nameof(RefreshAutoSwitch));
        }

        var newAutoApply = SettingsManager.Get("AutoApplyGpuClocks", 1) == 1;
        if (_autoApplyGpuClocks != newAutoApply)
        {
            _autoApplyGpuClocks = newAutoApply;
            OnPropertyChanged(nameof(AutoApplyGpuClocks));
        }


        var newDebugging = SettingsManager.Get("Debugging", SettingsManager.Get("DebugLogging", false));
        if (_isDebuggingEnabled != newDebugging)
        {
            _isDebuggingEnabled = newDebugging;
            LogManager.IsDebugEnabled = newDebugging;
            OnPropertyChanged(nameof(IsDebuggingEnabled));
            OnPropertyChanged(nameof(DebugActionsVisibility));
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _lifecycleCts.Cancel();
            _lifecycleCts.Dispose();
        }
        PausePolling();
        _applyBtnResetCts?.Cancel();
        _applyBtnResetCts?.Dispose();
        _applyBtnResetCts = null;
        _reportBtnResetCts?.Cancel();
        _reportBtnResetCts?.Dispose();
        _reportBtnResetCts = null;
        _copyBtnResetCts?.Cancel();
        _copyBtnResetCts?.Dispose();
        _copyBtnResetCts = null;
        _fanDebouncer.Dispose();
        _gpuManager.Dispose();
        try
        {
            _cpuUsageCounter?.Dispose();
        }
        catch (Exception ex)
        {
            LogManager.Debug($"PerformanceCounter dispose failed: {ex.Message}", "DashboardVM");
        }
        _cpuUsageCounter = null;
    }

    private static bool IsTestHost()
    {
        string procName = Process.GetCurrentProcess().ProcessName;
        return procName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
               procName.Contains("vstest", StringComparison.OrdinalIgnoreCase);
    }
}
