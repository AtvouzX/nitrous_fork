using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Enums;
using Nitrous.Interop;

namespace Nitrous.Managers;

public static class CpuPowerManager
{
    public static readonly string CachedPowerCfgPath = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
    public const string BoostModeGuid = "be337238-0d82-4146-a110-4a477b471251";

    public static readonly Guid GUID_PROCESSOR_SETTINGS_SUBGROUP = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid GUID_PROCTHROTTLEMIN = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    public static readonly Guid GUID_PROCTHROTTLEMAX = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid GUID_PERFBOOSTMODE = new("be337238-0d82-4146-a110-4a477b471251");


    private static readonly object _cacheLock = new();
    private static readonly SemaphoreSlim _applyGate = new(1, 1);

    // Cache the applied state to prevent redundant powercfg process executions
    private static int _lastAcMin = -1;
    private static int _lastAcMax = -1;
    private static int _lastAcBoost = -1;
    private static int _lastDcMin = -1;
    private static int _lastDcMax = -1;
    private static int _lastDcBoost = -1;
    private static Func<int, int, int, int, int, int, bool>? _applyLimitsOverride;

    internal static int ExecutionCount { get; private set; }

    internal static void SetLimitsApplierForTesting(Func<int, int, int, int, int, int, bool>? applier)
    {
        lock (_cacheLock)
        {
            _applyLimitsOverride = applier;
        }
    }

    internal static void ResetCacheForTesting()
    {
        lock (_cacheLock)
        {
            _lastAcMin = -1;
            _lastAcMax = -1;
            _lastAcBoost = -1;
            _lastDcMin = -1;
            _lastDcMax = -1;
            _lastDcBoost = -1;
            ExecutionCount = 0;
        }
    }

    public static (int acMin, int acMax, int acBoost, int dcMin, int dcMax, int dcBoost) GetProfileLimits(PowerProfile profile)
    {
        // By user requirement: Turbo Boost is disabled (PROCTHROTTLEMAX <= 99% and BoostMode = 0)
        // This stops aggressive CPU clock spikes and thermal surges on both Intel and AMD Ryzen.
        int acMin = 5;
        int acMax = 99;
        int acBoost = 0; // 0 = Disabled

        int dcMin = 5;
        int dcMax = 95;
        int dcBoost = 0; // 0 = Disabled

        switch (profile)
        {
            case PowerProfile.Eco:
                acMin = 5;
                acMax = 80;
                acBoost = 0;
                dcMin = 5;
                dcMax = 70;
                dcBoost = 0;
                break;
            case PowerProfile.Quiet:
                acMin = 5;
                acMax = 85;
                acBoost = 0;
                dcMin = 5;
                dcMax = 80;
                dcBoost = 0;
                break;
            case PowerProfile.Balanced:
                acMin = 5;
                acMax = 99;
                acBoost = 0;
                dcMin = 5;
                dcMax = 95;
                dcBoost = 0;
                break;
            case PowerProfile.Performance:
                acMin = 5;
                acMax = 100;
                acBoost = 2;
                dcMin = 5;
                dcMax = 99;
                dcBoost = 0;
                break;
            case PowerProfile.Turbo:
                acMin = 100;
                acMax = 100;
                acBoost = 2; // Aggressive only for dedicated Turbo on AC
                dcMin = 5;
                dcMax = 99;
                dcBoost = 0;
                break;
        }

        return (acMin, acMax, acBoost, dcMin, dcMax, dcBoost);
    }

    public static async Task ApplyProfileLimitsAsync(PowerProfile profile, bool isOnline = true)
    {
        var (acMin, acMax, acBoost, dcMin, dcMax, dcBoost) = GetProfileLimits(profile);

        lock (_cacheLock)
        {
            if (AreLimitsApplied(acMin, acMax, acBoost, dcMin, dcMax, dcBoost))
            {
                return;
            }
        }

        LogManager.Info($"Applying CPU limits for {profile}: AC={acMin}-{acMax}% (Boost {acBoost}), DC={dcMin}-{dcMax}% (Boost {dcBoost})", "CpuPower");
        await SetDualLimitsAsync(acMin, acMax, acBoost, dcMin, dcMax, dcBoost);
    }

    public static async Task RestoreDefaultsAsync(bool isOnline = true)
    {
        // Standard Windows default is 5% min, 100% max, Boost enabled (2 = Aggressive)
        lock (_cacheLock)
        {
            if (AreLimitsApplied(5, 100, 2, 5, 100, 2))
            {
                return;
            }
        }

        LogManager.Info("Restoring default CPU limits: AC=5-100% (Boost 2), DC=5-100% (Boost 2)", "CpuPower");
        await SetDualLimitsAsync(5, 100, 2, 5, 100, 2);
    }

    private static async Task SetDualLimitsAsync(int acMin, int acMax, int acBoost, int dcMin, int dcMax, int dcBoost)
    {
        await _applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Func<int, int, int, int, int, int, bool>? testApplier;
            lock (_cacheLock)
            {
                // Zero-Process Execution: Prevent redundant process spawns if state hasn't changed
                if (AreLimitsApplied(acMin, acMax, acBoost, dcMin, dcMax, dcBoost))
                {
                    return;
                }
                ExecutionCount++;
                testApplier = _applyLimitsOverride;
            }

            bool applied = testApplier != null
                ? testApplier(acMin, acMax, acBoost, dcMin, dcMax, dcBoost)
                : await Task.Run(() =>
                {
                    if (ApplyInProcessLimits(acMin, acMax, acBoost, dcMin, dcMax, dcBoost))
                    {
                        return true;
                    }

                    bool ok = RunPowerCfg($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN {acMin}");
                    ok &= RunPowerCfg($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX {acMax}");
                    ok &= RunPowerCfg($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR {BoostModeGuid} {acBoost}");

                    ok &= RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN {dcMin}");
                    ok &= RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX {dcMax}");
                    ok &= RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR {BoostModeGuid} {dcBoost}");

                    ok &= RunPowerCfg("/setactive SCHEME_CURRENT");
                    return ok;
                }).ConfigureAwait(false);

            if (applied)
            {
                lock (_cacheLock)
                {
                    _lastAcMin = acMin;
                    _lastAcMax = acMax;
                    _lastAcBoost = acBoost;
                    _lastDcMin = dcMin;
                    _lastDcMax = dcMax;
                    _lastDcBoost = dcBoost;
                }
            }
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private static bool AreLimitsApplied(int acMin, int acMax, int acBoost, int dcMin, int dcMax, int dcBoost)
    {
        return _lastAcMin == acMin && _lastAcMax == acMax && _lastAcBoost == acBoost &&
               _lastDcMin == dcMin && _lastDcMax == dcMax && _lastDcBoost == dcBoost;
    }

    internal const uint ErrorFileNotFound = 2;
    private static int _loggedMissingBoostGuid;

    internal static bool CheckAllPowerWritesSucceeded(params uint[] errorCodes)
    {
        foreach (uint code in errorCodes)
        {
            if (code != 0) return false;
        }
        return true;
    }

    internal static bool EvaluateInProcessWriteResult(
        uint acMinErr, uint acMaxErr, uint acBoostErr,
        uint dcMinErr, uint dcMaxErr, uint dcBoostErr,
        uint setActiveErr)
    {
        if (!CheckAllPowerWritesSucceeded(acMinErr, acMaxErr, dcMinErr, dcMaxErr, setActiveErr))
            return false;

        bool acBoostOk = acBoostErr == 0 || acBoostErr == ErrorFileNotFound;
        bool dcBoostOk = dcBoostErr == 0 || dcBoostErr == ErrorFileNotFound;
        return acBoostOk && dcBoostOk;
    }

    private static bool ApplyInProcessLimits(int acMin, int acMax, int acBoost, int dcMin, int dcMax, int dcBoost)
    {
        uint ret = Powrprof.PowerGetActiveScheme(IntPtr.Zero, out IntPtr activeGuidPtr);
        if (ret != 0 || activeGuidPtr == IntPtr.Zero) return false;

        try
        {
            Guid activeScheme = Marshal.PtrToStructure<Guid>(activeGuidPtr);
            Guid subGroup = GUID_PROCESSOR_SETTINGS_SUBGROUP;
            Guid setMin = GUID_PROCTHROTTLEMIN;
            Guid setMax = GUID_PROCTHROTTLEMAX;
            Guid setBoost = GUID_PERFBOOSTMODE;

            // Apply AC and DC settings and verify all Win32 return codes (0 == ERROR_SUCCESS)
            uint r1 = Powrprof.PowerWriteACValueIndex(IntPtr.Zero, ref activeScheme, ref subGroup, ref setMin, (uint)acMin);
            uint r2 = Powrprof.PowerWriteACValueIndex(IntPtr.Zero, ref activeScheme, ref subGroup, ref setMax, (uint)acMax);
            uint r3 = Powrprof.PowerWriteACValueIndex(IntPtr.Zero, ref activeScheme, ref subGroup, ref setBoost, (uint)acBoost);

            uint r4 = Powrprof.PowerWriteDCValueIndex(IntPtr.Zero, ref activeScheme, ref subGroup, ref setMin, (uint)dcMin);
            uint r5 = Powrprof.PowerWriteDCValueIndex(IntPtr.Zero, ref activeScheme, ref subGroup, ref setMax, (uint)dcMax);
            uint r6 = Powrprof.PowerWriteDCValueIndex(IntPtr.Zero, ref activeScheme, ref subGroup, ref setBoost, (uint)dcBoost);

            uint r7 = Powrprof.PowerSetActiveScheme(IntPtr.Zero, ref activeScheme);
            if (!EvaluateInProcessWriteResult(r1, r2, r3, r4, r5, r6, r7))
            {
                LogManager.Warn($"In-process power limit write returned non-zero status ({r1},{r2},{r3},{r4},{r5},{r6},{r7}); falling back to powercfg.", "CpuPower");
                return false;
            }

            if ((r3 == ErrorFileNotFound || r6 == ErrorFileNotFound) &&
                Interlocked.Exchange(ref _loggedMissingBoostGuid, 1) == 0 &&
                LogManager.IsDebugEnabled)
            {
                LogManager.Debug("PERFBOOSTMODE GUID absent in active power scheme; relying on PROCTHROTTLEMAX cap.", "CpuPower");
            }
            return true;
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Failed to apply in-process power limits: {ex.Message}", "CpuPower");
            return false;
        }
        finally
        {
            Kernel32.LocalFree(activeGuidPtr);
        }
    }

    private static bool RunPowerCfg(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(CachedPowerCfgPath, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            LogManager.Error($"PowerCfg execution error: {ex.Message}", ex, "CpuPower");
            return false;
        }
    }
}
