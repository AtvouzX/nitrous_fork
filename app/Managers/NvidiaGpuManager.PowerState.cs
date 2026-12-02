using System;
using System.Linq;
using System.Runtime.InteropServices;
using Nitrous.Helpers;
using Nitrous.Interop;

namespace Nitrous.Managers;

public partial class NvidiaGpuManager
{
    private const long InstanceIdRetryCooldownMs = 30_000;

    // Cached PNP instance ID for the NVIDIA dGPU, resolved once found.
    private static string? _nvidiaInstanceId;
    private static bool _instanceIdResolved;
    private static long _lastInstanceIdAttemptTick;
    private static readonly object _instanceIdLock = new();

    public static bool IsAcPowerConnected()
    {
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                   System.Windows.Forms.PowerLineStatus.Online;
        }
        catch (Exception ex)
        {
            LogManager.Debug($"IsAcPowerConnected failed: {ex.Message}", "NvidiaGpu");
            return true;
        }
    }

    private static string? GetCachedNvidiaInstanceId()
    {
        lock (_instanceIdLock)
        {
            if (!_instanceIdResolved)
            {
                long now = Environment.TickCount64;
                if (_lastInstanceIdAttemptTick == 0 ||
                    now - _lastInstanceIdAttemptTick >= InstanceIdRetryCooldownMs)
                {
                    _lastInstanceIdAttemptTick = now;
                    string? resolved = ResolveNvidiaInstanceId();
                    if (resolved != null)
                    {
                        _nvidiaInstanceId = resolved;
                        _instanceIdResolved = true;
                    }
                }
            }
            return _nvidiaInstanceId;
        }
    }

    /// <summary>
    /// Determines if the discrete NVIDIA GPU is powered on (D0) by reading its
    /// device power state from the Windows Configuration Manager API.
    /// This reads from Windows' own records — it never touches the GPU driver,
    /// so it cannot wake the GPU from D3Cold sleep.
    /// Matches the technique used by OpenSense (GpuPowerState.cs) and the
    /// NVIDIA GPU Activity tray icon.
    /// </summary>
    public static bool IsGpuAwake()
    {
        if (_isGpuAwakeForTesting.HasValue) return _isGpuAwakeForTesting.Value;

        try
        {
            string? instanceId = GetCachedNvidiaInstanceId();
            if (instanceId == null)
                return false;

            // Locate the device node by its PNP instance ID
            int cr = Cfgmgr32.CM_Locate_DevNode(out uint devInst, instanceId, Cfgmgr32.CM_LOCATE_DEVNODE_NORMAL);
            if (cr != Cfgmgr32.CR_SUCCESS)
                return false;

            // Read the CM_POWER_DATA structure from DEVPKEY_Device_PowerData
            // The PD_MostRecentPowerState field tells us the actual D-state.
            var powerData = new Cfgmgr32.CM_POWER_DATA();
            uint dataSize = (uint)Marshal.SizeOf<Cfgmgr32.CM_POWER_DATA>();
            uint propType = 0;

            var powerKey = Cfgmgr32.DEVPKEY_Device_PowerData;
            cr = Cfgmgr32.CM_Get_DevNode_Property(
                devInst,
                ref powerKey,
                out propType,
                ref powerData,
                ref dataSize,
                0);

            if (cr != Cfgmgr32.CR_SUCCESS)
                return false;

            // PowerDeviceD0 = 1 (fully powered / active)
            // PowerDeviceD1/D2/D3 = 2/3/4 (various sleep states including D3Cold)
            return powerData.PD_MostRecentPowerState == Cfgmgr32.PowerDeviceD0;
        }
        catch (Exception ex)
        {
            LogManager.Warn($"IsGpuAwake CM API failed: {ex.Message}", "NvidiaGpu");
        }

        // Ultimate fallback — assume awake so telemetry is never permanently blocked
        return true;
    }

    /// <summary>
    /// PCI identity of the installed NVIDIA adapter as
    /// <c>DEV_xxxx&amp;SUBSYS_xxxxxxxx</c>. Keys the vendor OC table.
    /// Reuses the cached CM API instance ID; never touches the GPU driver.
    /// </summary>
    internal static string? GetNvidiaPciId()
    {
        try
        {
            return VendorGpuOcDefaults.NormalizePciId(GetCachedNvidiaInstanceId());
        }
        catch (Exception ex)
        {
            LogManager.Debug($"GetNvidiaPciId failed: {ex.Message}", "NvidiaGpu");
            return null;
        }
    }

    /// <summary>
    /// Finds the PNP instance ID of the first NVIDIA PCI display adapter.
    /// Uses CM_Get_Device_ID_List filtered to the Display device class.
    /// </summary>
    private static string? ResolveNvidiaInstanceId()
    {
        try
        {
            // GUID_DEVCLASS_DISPLAY = {4D36E968-E325-11CE-BFC1-08002BE10318}
            string filter = "{4D36E968-E325-11CE-BFC1-08002BE10318}";

            int cr = Cfgmgr32.CM_Get_Device_ID_List_Size(out uint listSize, filter,
                Cfgmgr32.CM_GETIDLIST_FILTER_CLASS | Cfgmgr32.CM_GETIDLIST_FILTER_PRESENT);
            if (cr != Cfgmgr32.CR_SUCCESS || listSize == 0)
                return null;

            char[] buffer = new char[listSize];
            cr = Cfgmgr32.CM_Get_Device_ID_List(filter, buffer, listSize,
                Cfgmgr32.CM_GETIDLIST_FILTER_CLASS | Cfgmgr32.CM_GETIDLIST_FILTER_PRESENT);
            if (cr != Cfgmgr32.CR_SUCCESS)
                return null;

            // The buffer is a multi-string (null-separated, double-null terminated)
            string allIds = new string(buffer);
            string[] ids = allIds.Split('\0', StringSplitOptions.RemoveEmptyEntries);

            // Find the NVIDIA GPU by its PCI vendor ID (VEN_10DE)
            return ids.FirstOrDefault(id =>
                id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            LogManager.Warn($"ResolveNvidiaInstanceId failed: {ex.Message}", "NvidiaGpu");
            return null;
        }
    }
}
