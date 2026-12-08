using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using System.Threading.Tasks;
using Nitrous.Interop;

namespace Nitrous.Managers;

public enum AcerServiceState
{
    Running = 0,
    StoppedEnabled = 1,
    Disabled = 2,
}

public class AcerServiceInfo
{
    public string ServiceName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public ServiceControllerStatus Status { get; set; }
    public ServiceStartMode StartType { get; set; } = ServiceStartMode.Manual;
    public ServiceStartMode? SavedOriginalStartType { get; set; }
    public AcerServiceMetadata Metadata { get; set; } = AcerServiceCatalog.GetMetadata(null);

    public bool IsRunning => Status == ServiceControllerStatus.Running || Status == ServiceControllerStatus.StartPending;
    public bool IsDisabled => StartType == ServiceStartMode.Disabled;
    public AcerServiceState State => IsRunning
        ? AcerServiceState.Running
        : IsDisabled
            ? AcerServiceState.Disabled
            : AcerServiceState.StoppedEnabled;
    public string ShortTitle => Metadata.ShortTitle;
    public string CategoryLabel => AcerServiceCatalog.GetCategoryLabel(Metadata.Category);
    public string StatusLabel => IsRunning ? "RUNNING" : "STOPPED";
    public string StartTypeLabel => FormatStartType(StartType);
    public string OriginalStartTypeLabel => SavedOriginalStartType.HasValue
        ? FormatStartType(SavedOriginalStartType.Value)
        : "NOT SAVED";
    public string RecommendationDetailLabel => Metadata.RecommendedOff
        ? "RECOMMENDED OFF (SAFE)"
        : "OPTIONAL — AI CAMERA / PURIFIEDVIEW";
    public string SingleActionLabel => IsRunning ? "STOP & DISABLE SERVICE" : "ENABLE & START SERVICE";
    public string SingleActionHint => IsRunning
        ? "Stops this service now and sets Windows startup type to Disabled."
        : $"Restores startup type to {(SavedOriginalStartType.HasValue ? FormatStartType(SavedOriginalStartType.Value) : "AUTOMATIC")} and starts this service.";

    private static string FormatStartType(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Automatic => "AUTOMATIC",
        ServiceStartMode.Manual => "MANUAL",
        ServiceStartMode.Disabled => "DISABLED",
        ServiceStartMode.Boot => "BOOT",
        ServiceStartMode.System => "SYSTEM",
        _ => mode.ToString().ToUpperInvariant(),
    };
}

public class AcerServiceSummary
{
    public int TotalFound { get; set; }
    public int RunningCount { get; set; }
    public int DisabledCount { get; set; }
    public int RecommendedActionableCount { get; set; }
    public int AllActionableCount { get; set; }
    public int RestorableCount { get; set; }
    public int AiCameraRunningCount { get; set; }
    public List<AcerServiceInfo> Services { get; set; } = new();
}

internal readonly record struct RawServiceSnapshot(
    string ServiceName,
    string DisplayName,
    ServiceControllerStatus Status,
    ServiceStartMode StartType);

internal interface IAcerServiceBackend
{
    IReadOnlyList<RawServiceSnapshot> GetTargetServiceSnapshots();
    bool StopAndDisable(string serviceName);
    bool RestoreAndStart(string serviceName, uint startType);
}

public static class AcerServiceManager
{
    internal const string OriginalStartTypesSettingKey = "AcerServiceOriginalStartTypes";

    public static readonly string[] TargetServices =
        AcerServiceCatalog.All.Select(m => m.ServiceName).ToArray();

    private static readonly IAcerServiceBackend DefaultBackend = new WindowsAcerServiceBackend();
    private static volatile IAcerServiceBackend _backend = DefaultBackend;
    private static readonly object _serviceOpLock = new();

    internal static void SetBackendForTesting(IAcerServiceBackend? backend)
    {
        _backend = backend ?? DefaultBackend;
    }

    /// <summary>
    /// Safely disposes all ServiceController instances in the specified collection.
    /// </summary>
    public static void DisposeServices(IEnumerable<ServiceController>? services)
    {
        if (services == null) return;
        foreach (var svc in services)
        {
            try
            {
                svc.Dispose();
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to dispose ServiceController: {ex.Message}", "AcerService");
            }
        }
    }

    /// <summary>
    /// Enumerates all Windows services, filtering for target Acer services while immediately disposing all non-matching services.
    /// The caller is responsible for disposing the returned list of services (e.g. via <see cref="DisposeServices"/>).
    /// </summary>
    public static List<ServiceController> GetTargetServices()
    {
        var targetList = new List<ServiceController>();
        ServiceController[]? allServices = null;
        try
        {
            allServices = ServiceController.GetServices();
            foreach (var svc in allServices)
            {
                if (TargetServices.Contains(svc.ServiceName, StringComparer.OrdinalIgnoreCase))
                {
                    targetList.Add(svc);
                }
                else
                {
                    try
                    {
                        svc.Dispose();
                    }
                    catch (Exception ex)
                    {
                        LogManager.Debug($"Failed to dispose non-target ServiceController '{svc.ServiceName}': {ex.Message}", "AcerService");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Failed to enumerate services: {ex.Message}", "AcerService");
            DisposeServices(allServices);
            DisposeServices(targetList);
            targetList.Clear();
        }

        return targetList;
    }

    public static AcerServiceSummary GetServiceSummary()
    {
        var summary = new AcerServiceSummary();
        try
        {
            var snapshots = _backend.GetTargetServiceSnapshots();
            var savedStartTypes = LoadOriginalStartTypes();
            var items = new List<AcerServiceInfo>(snapshots.Count);

            foreach (var snap in snapshots)
            {
                var metadata = AcerServiceCatalog.GetMetadata(snap.ServiceName);
                ServiceStartMode? savedMode = savedStartTypes.TryGetValue(snap.ServiceName, out uint rawStart)
                    ? TryParseStartMode(rawStart)
                    : null;

                var info = new AcerServiceInfo
                {
                    ServiceName = snap.ServiceName,
                    DisplayName = snap.DisplayName,
                    Status = snap.Status,
                    StartType = snap.StartType,
                    SavedOriginalStartType = savedMode,
                    Metadata = metadata,
                };
                items.Add(info);

                summary.TotalFound++;
                if (info.State == AcerServiceState.Running) summary.RunningCount++;
                if (info.State == AcerServiceState.Disabled) summary.DisabledCount++;
                if (metadata.RecommendedOff && info.State != AcerServiceState.Disabled) summary.RecommendedActionableCount++;
                if (info.State != AcerServiceState.Disabled) summary.AllActionableCount++;
                if (info.State != AcerServiceState.Running) summary.RestorableCount++;
                if (metadata.Category == AcerServiceCategory.AiCamera && info.State != AcerServiceState.Disabled)
                    summary.AiCameraRunningCount++;
            }

            items.Sort((a, b) =>
            {
                int catCmp = AcerServiceCatalog.GetCategoryOrder(a.Metadata.Category)
                    .CompareTo(AcerServiceCatalog.GetCategoryOrder(b.Metadata.Category));
                return catCmp != 0 ? catCmp : string.Compare(a.ServiceName, b.ServiceName, StringComparison.OrdinalIgnoreCase);
            });
            summary.Services = items;
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Failed to inspect services: {ex.Message}", "AcerService");
        }

        return summary;
    }

    public static async Task StopAndDisableRecommendedAsync()
    {
        await Task.Run(() => StopAndDisableFiltered(meta => meta.RecommendedOff));
    }

    public static async Task StopAndDisableAllAsync()
    {
        await Task.Run(() => StopAndDisableFiltered(_ => true));
    }

    public static Task<bool> StopAndDisableQuickAccessOsdServicesAsync()
    {
        return Task.Run(() => StopAndDisableFiltered(meta => AcerServiceCatalog.IsQuickAccessOsdService(meta.ServiceName)));
    }

    public static async Task StopAndDisableSingleAsync(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return;

        await Task.Run(() =>
        {
            lock (_serviceOpLock)
            {
                try
                {
                    var snapshots = _backend.GetTargetServiceSnapshots();
                    var match = snapshots.FirstOrDefault(s =>
                        string.Equals(s.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));

                    var savedStartTypes = LoadOriginalStartTypes();
                    bool modified = false;
                    if (!string.IsNullOrEmpty(match.ServiceName))
                    {
                        modified = RecordOriginalStartTypeIfUnset(match.ServiceName, match.StartType, savedStartTypes);
                    }

                    if (_backend.StopAndDisable(serviceName) && modified)
                    {
                        SaveOriginalStartTypes(savedStartTypes);
                    }
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"Failed to stop/disable service '{serviceName}': {ex.Message}", "AcerService");
                }
            }
        });
    }

    public static async Task RestoreAndStartSingleAsync(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return;

        await Task.Run(() =>
        {
            lock (_serviceOpLock)
            {
                try
                {
                    var savedStartTypes = LoadOriginalStartTypes();
                    uint restoreStartType = ResolveRestoreStartType(serviceName, savedStartTypes);
                    if (_backend.RestoreAndStart(serviceName, restoreStartType) && savedStartTypes.Remove(serviceName))
                    {
                        SaveOriginalStartTypes(savedStartTypes);
                    }
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"Failed to restore/start service '{serviceName}': {ex.Message}", "AcerService");
                }
            }
        });
    }

    public static async Task RestoreAndStartAllAsync()
    {
        await Task.Run(() => RestoreAndStartFiltered(_ => true));
    }

    public static Task<bool> RestoreAndStartQuickAccessOsdServicesAsync()
    {
        return Task.Run(() => RestoreAndStartFiltered(AcerServiceCatalog.IsQuickAccessOsdService));
    }

    private static bool RestoreAndStartFiltered(Func<string, bool> predicate)
    {
        lock (_serviceOpLock)
        {
            try
            {
                var snapshots = _backend.GetTargetServiceSnapshots();
                var savedStartTypes = LoadOriginalStartTypes();
                bool modified = false;
                bool anySuccess = false;

                foreach (var snap in snapshots)
                {
                    if (!predicate(snap.ServiceName)) continue;

                    uint restoreStartType = ResolveRestoreStartType(snap.ServiceName, savedStartTypes);
                    if (_backend.RestoreAndStart(snap.ServiceName, restoreStartType))
                    {
                        anySuccess = true;
                        if (savedStartTypes.Remove(snap.ServiceName))
                        {
                            modified = true;
                        }
                    }
                }

                if (modified)
                {
                    SaveOriginalStartTypes(savedStartTypes);
                }

                return anySuccess;
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to restore/start Acer services: {ex.Message}", "AcerService");
                return false;
            }
        }
    }

    private static bool StopAndDisableFiltered(Func<AcerServiceMetadata, bool> predicate)
    {
        lock (_serviceOpLock)
        {
            try
            {
                var snapshots = _backend.GetTargetServiceSnapshots();
                var savedStartTypes = LoadOriginalStartTypes();
                bool modified = false;
                bool anySuccess = false;

                foreach (var snap in snapshots)
                {
                    var metadata = AcerServiceCatalog.GetMetadata(snap.ServiceName);
                    if (!predicate(metadata)) continue;

                    bool recorded = RecordOriginalStartTypeIfUnset(snap.ServiceName, snap.StartType, savedStartTypes);
                    if (_backend.StopAndDisable(snap.ServiceName))
                    {
                        anySuccess = true;
                        if (recorded)
                        {
                            modified = true;
                        }
                    }
                }

                if (modified)
                {
                    SaveOriginalStartTypes(savedStartTypes);
                }

                return anySuccess;
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to stop/disable filtered Acer services: {ex.Message}", "AcerService");
                return false;
            }
        }
    }

    internal static Dictionary<string, uint> LoadOriginalStartTypes()
    {
        var result = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        string raw = SettingsManager.GetString(OriginalStartTypesSettingKey, string.Empty);
        if (string.IsNullOrWhiteSpace(raw)) return result;

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, uint>>(raw);
            if (parsed != null)
            {
                foreach (var kvp in parsed)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key)
                        && (kvp.Value == Advapi32.SERVICE_AUTO_START || kvp.Value == Advapi32.SERVICE_DEMAND_START))
                    {
                        result[kvp.Key] = kvp.Value;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Failed to parse {OriginalStartTypesSettingKey}: {ex.Message}", "AcerService");
        }

        return result;
    }

    internal static void SaveOriginalStartTypes(IDictionary<string, uint> map)
    {
        if (map == null || map.Count == 0)
        {
            SettingsManager.Delete(OriginalStartTypesSettingKey);
            return;
        }

        var normalized = new Dictionary<string, uint>(map, StringComparer.OrdinalIgnoreCase);
        SettingsManager.Save(OriginalStartTypesSettingKey, JsonSerializer.Serialize(normalized));
    }

    internal static bool RecordOriginalStartTypeIfUnset(
        string serviceName,
        ServiceStartMode currentStartType,
        IDictionary<string, uint> savedMap)
    {
        if (string.IsNullOrWhiteSpace(serviceName) || savedMap.ContainsKey(serviceName))
        {
            return false;
        }

        uint? code = currentStartType switch
        {
            ServiceStartMode.Automatic => Advapi32.SERVICE_AUTO_START,
            ServiceStartMode.Manual => Advapi32.SERVICE_DEMAND_START,
            _ => null,
        };

        if (!code.HasValue) return false;
        savedMap[serviceName] = code.Value;
        return true;
    }

    internal static uint ResolveRestoreStartType(
        string serviceName,
        IReadOnlyDictionary<string, uint> savedMap)
    {
        if (!string.IsNullOrWhiteSpace(serviceName)
            && savedMap.TryGetValue(serviceName, out uint saved)
            && (saved == Advapi32.SERVICE_AUTO_START || saved == Advapi32.SERVICE_DEMAND_START))
        {
            return saved;
        }

        return Advapi32.SERVICE_AUTO_START;
    }

    internal static ServiceStartMode? TryParseStartMode(uint raw) => raw switch
    {
        Advapi32.SERVICE_AUTO_START => ServiceStartMode.Automatic,
        Advapi32.SERVICE_DEMAND_START => ServiceStartMode.Manual,
        _ => null,
    };

    private static bool ChangeServiceStartType(ServiceController svc, uint startType)
    {
        try
        {
            bool success = Advapi32.ChangeServiceConfig(
                svc.ServiceHandle.DangerousGetHandle(),
                Advapi32.SERVICE_NO_CHANGE,
                startType,
                Advapi32.SERVICE_NO_CHANGE,
                null,
                null,
                IntPtr.Zero,
                null,
                null,
                null,
                null);

            if (!success)
            {
                int error = Marshal.GetLastWin32Error();
                LogManager.Warn($"ChangeServiceConfig failed for {svc.ServiceName} with Win32 error {error}", "AcerService");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Exception changing start type for {svc.ServiceName}: {ex.Message}", "AcerService");
            return false;
        }
    }

    internal static bool StopAndDisableCore(
        Func<bool> disableStartType,
        Func<bool> needsStop,
        Action stopService,
        Action waitForStop,
        string serviceName)
    {
        if (!disableStartType())
        {
            return false;
        }

        if (needsStop())
        {
            stopService();
            try
            {
                waitForStop();
            }
            catch (System.ServiceProcess.TimeoutException ex)
            {
                LogManager.Warn(
                    $"Stop timed out for '{serviceName}'; service is already disabled: {ex.Message}",
                    "AcerService");
            }
        }

        return true;
    }

    private sealed class WindowsAcerServiceBackend : IAcerServiceBackend
    {
        public IReadOnlyList<RawServiceSnapshot> GetTargetServiceSnapshots()
        {
            var snapshots = new List<RawServiceSnapshot>();
            var targets = GetTargetServices();
            try
            {
                foreach (var svc in targets)
                {
                    ServiceStartMode startType = ServiceStartMode.Manual;
                    try
                    {
                        startType = svc.StartType;
                    }
                    catch (Exception ex)
                    {
                        LogManager.Debug($"Failed to read StartType for {svc.ServiceName}: {ex.Message}", "AcerService");
                    }

                    snapshots.Add(new RawServiceSnapshot(
                        svc.ServiceName,
                        svc.DisplayName,
                        svc.Status,
                        startType));
                }
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to read Acer service snapshots: {ex.Message}", "AcerService");
            }
            finally
            {
                DisposeServices(targets);
            }

            return snapshots;
        }

        public bool StopAndDisable(string serviceName)
        {
            try
            {
                using var svc = new ServiceController(serviceName);
                ServiceControllerStatus status;
                try
                {
                    status = svc.Status;
                }
                catch (InvalidOperationException ex)
                {
                    LogManager.Debug($"Acer service '{serviceName}' not found during stop: {ex.Message}", "AcerService");
                    return false;
                }

                LogManager.Info($"Stopping and disabling Acer service: {svc.ServiceName}", "AcerService");
                return StopAndDisableCore(
                    () => ChangeServiceStartType(svc, Advapi32.SERVICE_DISABLED),
                    () => status != ServiceControllerStatus.Stopped && status != ServiceControllerStatus.StopPending,
                    svc.Stop,
                    () => svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(3)),
                    serviceName);
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to stop/disable {serviceName}: {ex.Message}", "AcerService");
                return false;
            }
        }

        public bool RestoreAndStart(string serviceName, uint startType)
        {
            try
            {
                using var svc = new ServiceController(serviceName);
                ServiceControllerStatus status;
                try
                {
                    status = svc.Status;
                }
                catch (InvalidOperationException ex)
                {
                    LogManager.Debug($"Acer service '{serviceName}' not found during restore: {ex.Message}", "AcerService");
                    return false;
                }

                LogManager.Info($"Restoring and starting Acer service: {svc.ServiceName} (StartType={startType})", "AcerService");
                if (!ChangeServiceStartType(svc, startType))
                {
                    return false;
                }

                if (status != ServiceControllerStatus.Running && status != ServiceControllerStatus.StartPending)
                {
                    svc.Start();
                    svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(3));
                }

                return true;
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to restore/start {serviceName}: {ex.Message}", "AcerService");
                return false;
            }
        }
    }
}
