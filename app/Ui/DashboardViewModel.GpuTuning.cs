using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Nitrous.Enums;
using Nitrous.Managers;
using Nitrous.Mvvm;

namespace Nitrous.Ui;

public partial class DashboardViewModel
{
    public enum GpuAlertLevel
    {
        Info,
        Warning,
        Error,
        Success
    }

    private string _applyBtnText = "APPLY";

    public string ApplyBtnText
    {
        get => _applyBtnText;
        set => SetProperty(ref _applyBtnText, value);
    }

    private string _applyBtnColor = "#D94E1F";

    public string ApplyBtnColor
    {
        get => _applyBtnColor;
        set => SetProperty(ref _applyBtnColor, value);
    }

    private Visibility _gpuAlertVisibility = Visibility.Collapsed;

    public Visibility GpuAlertVisibility
    {
        get => _gpuAlertVisibility;
        set => SetProperty(ref _gpuAlertVisibility, value);
    }

    private string _gpuAlertTitle = string.Empty;

    public string GpuAlertTitle
    {
        get => _gpuAlertTitle;
        set => SetProperty(ref _gpuAlertTitle, value);
    }

    private string _gpuAlertMessage = string.Empty;

    public string GpuAlertMessage
    {
        get => _gpuAlertMessage;
        set => SetProperty(ref _gpuAlertMessage, value);
    }

    private string _gpuAlertBackground = "#08080A";

    public string GpuAlertBackground
    {
        get => _gpuAlertBackground;
        set => SetProperty(ref _gpuAlertBackground, value);
    }

    private string _gpuAlertBorder = "#E85D2A";

    public string GpuAlertBorder
    {
        get => _gpuAlertBorder;
        set => SetProperty(ref _gpuAlertBorder, value);
    }

    private string _gpuAlertForeground = "#E85D2A";

    public string GpuAlertForeground
    {
        get => _gpuAlertForeground;
        set => SetProperty(ref _gpuAlertForeground, value);
    }

    private string _gpuAlertIcon = "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M13,17H11V15H13V17M13,13H11V7H13V13Z";

    public string GpuAlertIcon
    {
        get => _gpuAlertIcon;
        set => SetProperty(ref _gpuAlertIcon, value);
    }

    private int _gpuCoreOffset;

    public int GpuCoreOffset
    {
        get => _gpuCoreOffset;
        set => SetProperty(ref _gpuCoreOffset, value);
    }

    private int _gpuMemoryOffset;

    public int GpuMemoryOffset
    {
        get => _gpuMemoryOffset;
        set => SetProperty(ref _gpuMemoryOffset, value);
    }

    public ICommand ApplyGpuClocksCommand { get; private set; } = null!;
    public ICommand ResetGpuClocksCommand { get; private set; } = null!;
    public ICommand DismissGpuAlertCommand { get; private set; } = null!;

    private enum GpuTuningOperation
    {
        Idle = 0,
        Applying = 1,
        Resetting = 2
    }

    private bool _useVendorGpuDefaults;
    private int _vendorDefaultsSeq;
    private GpuTuningOperation _gpuTuningOp;
    private CancellationTokenSource? _applyBtnResetCts;

    internal bool IsGpuTuningBusyForTesting => _gpuTuningOp != GpuTuningOperation.Idle;

    public bool UseVendorGpuDefaults
    {
        get => _useVendorGpuDefaults;
        set
        {
            if (!SetProperty(ref _useVendorGpuDefaults, value)) return;
            _userMutatedPowerOrGpu = true;
            int seq = Interlocked.Increment(ref _vendorDefaultsSeq);
            _ = ApplyVendorGpuDefaultsAsync(value, seq);
        }
    }

    // Static per-machine text computed once: names the exact offsets this SKU receives.
    public string UseVendorGpuDefaultsTooltip { get; private set; } =
        "Applies NitroSense's per-laptop GPU offsets. Custom profiles are never overwritten.";

    private async Task ApplyVendorGpuDefaultsAsync(bool enable, int seq)
    {
        try
        {
            await _gpuManager.SetUseVendorGpuDefaultsAsync(enable);
            if (seq != Volatile.Read(ref _vendorDefaultsSeq) ||
                _gpuTuningOp != GpuTuningOperation.Idle ||
                _disposed)
            {
                return;
            }
            var (core, memory) = _gpuManager.ResolveProfileOffsets(ActivePowerProfile);
            GpuCoreOffset = core;
            GpuMemoryOffset = memory;
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Failed to apply vendor GPU defaults: {ex.Message}", "DashboardVM");
        }
    }

    private async Task ResetApplyButtonAfterDelayAsync()
    {
        _applyBtnResetCts?.Cancel();
        _applyBtnResetCts?.Dispose();
        var cts = new CancellationTokenSource();
        _applyBtnResetCts = cts;
        try
        {
            await Task.Delay(2000, cts.Token);
            ApplyBtnText = "APPLY";
            ApplyBtnColor = "#D94E1F";
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void InitializeGpuTuning()
    {
        DismissGpuAlertCommand = new RelayCommand(_ => DismissGpuAlert());

        _useVendorGpuDefaults = SettingsManager.GetInt(VendorGpuOcDefaults.ToggleSettingKey, 0) == 1;
        UseVendorGpuDefaultsTooltip =
            VendorGpuOcDefaults.DescribeOffsets(NvidiaGpuManager.GetNvidiaPciId());

        ApplyGpuClocksCommand = new RelayCommand(_ =>
        {
            if (_gpuTuningOp != GpuTuningOperation.Idle) return;
            _gpuTuningOp = GpuTuningOperation.Applying;
            bool scheduleBtnReset = false;
            try
            {
                _userMutatedPowerOrGpu = true;
                // 1. Validate range BEFORE persisting to registry so invalid offsets never overwrite profile state
                if (GpuCoreOffset < NvidiaGpuManager.MinCoreOffset || GpuCoreOffset > NvidiaGpuManager.MaxCoreOffset ||
                    GpuMemoryOffset < NvidiaGpuManager.MinMemoryOffset ||
                    GpuMemoryOffset > NvidiaGpuManager.MaxMemoryOffset)
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Error,
                        "Offsets Out of Range",
                        $"Clock offsets exceed supported hardware limits (Core: {NvidiaGpuManager.MinCoreOffset} to +{NvidiaGpuManager.MaxCoreOffset} MHz, Memory: {NvidiaGpuManager.MinMemoryOffset} to +{NvidiaGpuManager.MaxMemoryOffset} MHz).");

                    ApplyBtnText = "INVALID";
                    ApplyBtnColor = "#E5484D";
                    scheduleBtnReset = true;
                    return;
                }

                var currentProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

                // Save to the active profile configuration
                _gpuManager.SaveCustomProfileOc(currentProfile, GpuCoreOffset, GpuMemoryOffset);

                // 2. Check if running on Battery (DC)
                bool isAcOnline = NvidiaGpuManager.IsAcPowerConnected();
                if (!isAcOnline)
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Warning,
                        "GPU Tuning Deferred (On Battery)",
                        "Discrete GPU overclocking is disabled on battery power to preserve D3Cold sleep and battery life. Your offsets are saved and will automatically apply when connected to AC power.",
                        "M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z");

                    ApplyBtnText = "SAVED";
                    ApplyBtnColor = "#E85D2A";
                    scheduleBtnReset = true;
                    return;
                }

                // 3. Check if GPU is asleep in D3Cold (Optimus)
                if (!NvidiaGpuManager.IsGpuAwake())
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Warning,
                        "GPU in D3Cold Sleep",
                        "The discrete GPU is asleep to conserve power. Your offsets are saved and will automatically apply when the GPU wakes up (you can toggle this in Settings).",
                        "M12.3,2A10,10 0 0,0 1.9,14.42C3.12,17.7 6.3,20 10,20A10,10 0 0,0 20,10C20,6.3 17.7,3.12 14.42,1.9C13.72,1.75 13,1.67 12.3,2Z");

                    ApplyBtnText = "SAVED";
                    ApplyBtnColor = "#E85D2A";
                    scheduleBtnReset = true;
                    return;
                }

                // 4. Check if GPU / NvAPI is valid (lazily initializes if awake)
                if (!_gpuManager.EnsureInitialized())
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Error,
                        "NVIDIA NvAPI Unavailable",
                        "Could not establish communication with the discrete GPU via NvAPI. Ensure official NVIDIA graphics drivers are running.");

                    ApplyBtnText = "UNAVAILABLE";
                    ApplyBtnColor = "#E5484D";
                    scheduleBtnReset = true;
                    return;
                }

                // 5. Apply clocks to physical GPU
                int result = _gpuManager.SetClocks(GpuCoreOffset, GpuMemoryOffset);

                if (result == 1)
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Success,
                        "Clock Offsets Applied",
                        $"Core offset: {(GpuCoreOffset >= 0 ? "+" : "")}{GpuCoreOffset} MHz | Memory offset: {(GpuMemoryOffset >= 0 ? "+" : "")}{GpuMemoryOffset} MHz committed to discrete GPU.");

                    ApplyBtnText = "APPLIED!";
                    ApplyBtnColor = "#4CAF7D";
                }
                else
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Error,
                        "Driver Rejected Offsets",
                        "The NVIDIA driver rejected the requested clock frequencies. The hardware or driver limits were exceeded. Try lower offset values.");

                    ApplyBtnText = "REJECTED";
                    ApplyBtnColor = "#E5484D";
                }

                scheduleBtnReset = true;
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to apply GPU clocks: {ex.Message}", "DashboardVM");
                ShowGpuAlert(
                    GpuAlertLevel.Error,
                    "Application Error",
                    $"An unexpected error occurred while applying clock offsets: {ex.Message}");

                ApplyBtnText = "ERROR";
                ApplyBtnColor = "#E5484D";
                scheduleBtnReset = true;
            }
            finally
            {
                _gpuTuningOp = GpuTuningOperation.Idle;
                if (scheduleBtnReset)
                {
                    _ = ResetApplyButtonAfterDelayAsync();
                }
            }
        });

        ResetGpuClocksCommand = new RelayCommand(async _ =>
        {
            if (_gpuTuningOp != GpuTuningOperation.Idle) return;
            _gpuTuningOp = GpuTuningOperation.Resetting;
            try
            {
                _userMutatedPowerOrGpu = true;
                var currentProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

                var (defaultCore, defaultMemory) = _gpuManager.GetDefaultProfileOffsets(currentProfile);
                GpuCoreOffset = defaultCore;
                GpuMemoryOffset = defaultMemory;

                if (defaultCore == 0 && defaultMemory == 0)
                {
                    ShowGpuAlert(
                        GpuAlertLevel.Info,
                        "Clocks Reset to Stock",
                        "GPU core and memory offsets have been reverted to factory stock settings (0 MHz).",
                        "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M13,17H11V11H13V17M13,9H11V7H13V9Z");
                }
                else
                {
                    string coreStr = $"{(defaultCore >= 0 ? "+" : "")}{defaultCore}";
                    string memStr = $"{(defaultMemory >= 0 ? "+" : "")}{defaultMemory}";
                    ShowGpuAlert(
                        GpuAlertLevel.Info,
                        "Clocks Reset to Vendor Defaults",
                        $"GPU offsets reverted to vendor defaults (Core: {coreStr} MHz, Memory: {memStr} MHz).",
                        "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M13,17H11V11H13V17M13,9H11V7H13V9Z");
                }

                // Wipe custom save and load default config
                await _gpuManager.ResetProfileToDefaultsAsync(currentProfile);
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to reset GPU clocks: {ex.Message}", "DashboardVM");
            }
            finally
            {
                _gpuTuningOp = GpuTuningOperation.Idle;
            }
        });
    }

    public void ShowGpuAlert(GpuAlertLevel level, string title, string message, string? customIcon = null)
    {
        GpuAlertTitle = title;
        GpuAlertMessage = message;

        switch (level)
        {
            case GpuAlertLevel.Success:
                GpuAlertBackground = "#08080A";
                GpuAlertBorder = "#4CAF7D";
                GpuAlertForeground = "#4CAF7D";
                GpuAlertIcon = customIcon ??
                               "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M10,17L5,12L6.41,10.59L10,14.17L17.59,6.58L19,8L10,17Z";
                break;
            case GpuAlertLevel.Warning:
                GpuAlertBackground = "#08080A";
                GpuAlertBorder = "#E85D2A";
                GpuAlertForeground = "#E85D2A";
                GpuAlertIcon = customIcon ??
                               "M12,2L1,21H23L12,2M12,6L19.53,19H4.47L12,6M11,10V14H13V10H11M11,16V18H13V16H11Z";
                break;
            case GpuAlertLevel.Error:
                GpuAlertBackground = "#08080A";
                GpuAlertBorder = "#E5484D";
                GpuAlertForeground = "#E5484D";
                GpuAlertIcon = customIcon ??
                               "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M13,17H11V15H13V17M13,13H11V7H13V13Z";
                break;
            case GpuAlertLevel.Info:
            default:
                GpuAlertBackground = "#08080A";
                GpuAlertBorder = "#B8B8C2";
                GpuAlertForeground = "#B8B8C2";
                GpuAlertIcon = customIcon ??
                               "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M13,17H11V11H13V17M13,9H11V7H13V9Z";
                break;
        }

        GpuAlertVisibility = Visibility.Visible;
    }

    public void DismissGpuAlert()
    {
        GpuAlertVisibility = Visibility.Collapsed;
    }
}

