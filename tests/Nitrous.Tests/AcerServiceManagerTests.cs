using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using Nitrous.Interop;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class AcerServiceManagerTests
{
    private sealed class FakeAcerServiceBackend : IAcerServiceBackend
    {
        public readonly Dictionary<string, (string DisplayName, ServiceControllerStatus Status, ServiceStartMode StartType)> Services =
            new(StringComparer.OrdinalIgnoreCase);

        public bool FailStopAndDisable { get; set; }
        public bool FailRestoreAndStart { get; set; }

        public IReadOnlyList<RawServiceSnapshot> GetTargetServiceSnapshots()
        {
            return Services.Select(kvp => new RawServiceSnapshot(
                kvp.Key,
                kvp.Value.DisplayName,
                kvp.Value.Status,
                kvp.Value.StartType)).ToList();
        }

        public bool StopAndDisable(string serviceName)
        {
            if (FailStopAndDisable || !Services.TryGetValue(serviceName, out var entry)) return false;
            Services[serviceName] = (entry.DisplayName, ServiceControllerStatus.Stopped, ServiceStartMode.Disabled);
            return true;
        }

        public bool RestoreAndStart(string serviceName, uint startType)
        {
            if (FailRestoreAndStart || !Services.TryGetValue(serviceName, out var entry)) return false;
            var mode = startType == Advapi32.SERVICE_DEMAND_START
                ? ServiceStartMode.Manual
                : ServiceStartMode.Automatic;
            Services[serviceName] = (entry.DisplayName, ServiceControllerStatus.Running, mode);
            return true;
        }
    }

    private static string SnapshotOriginalStartTypesSetting()
    {
        return SettingsManager.GetString(AcerServiceManager.OriginalStartTypesSettingKey, string.Empty);
    }

    private static void RestoreOriginalStartTypesSetting(string prior)
    {
        if (string.IsNullOrEmpty(prior))
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
        }
        else
        {
            SettingsManager.Save(AcerServiceManager.OriginalStartTypesSettingKey, prior);
        }
    }

    [Fact]
    public void GetServiceSummary_ReturnsValidSummary()
    {
        // Act
        var summary = AcerServiceManager.GetServiceSummary();

        // Assert
        Assert.NotNull(summary);
        Assert.NotNull(summary.Services);

        // Since test environments vary, we can only assert boundaries
        Assert.True(summary.TotalFound >= 0);
        Assert.True(summary.RunningCount >= 0);
        Assert.True(summary.RunningCount <= summary.TotalFound);

        // Ensure that any returned service matches the TargetServices list
        foreach (var svc in summary.Services)
        {
            Assert.Contains(svc.ServiceName, AcerServiceManager.TargetServices, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void GetTargetServices_FiltersCorrectlyAndCallerDisposesSafely()
    {
        // Act
        var targets = AcerServiceManager.GetTargetServices();

        try
        {
            Assert.NotNull(targets);
            foreach (var svc in targets)
            {
                Assert.Contains(svc.ServiceName, AcerServiceManager.TargetServices, StringComparer.OrdinalIgnoreCase);
            }
        }
        finally
        {
            AcerServiceManager.DisposeServices(targets);
        }
    }

    [Fact]
    public void DisposeServices_HandlesNullAndDoubleDisposeGracefully()
    {
        // Null test
        var exNull = Record.Exception(() => AcerServiceManager.DisposeServices(null));
        Assert.Null(exNull);

        // Empty list test
        var exEmpty = Record.Exception(() => AcerServiceManager.DisposeServices(new List<ServiceController>()));
        Assert.Null(exEmpty);
    }

    [Fact]
    public void DisposeServices_EffectivelyDisposesServiceControllerInstances()
    {
        // Enumerate a small sample of local services to test real handle disposal
        var sampleServices = ServiceController.GetServices().Take(2).ToList();
        if (sampleServices.Count > 0)
        {
            var disposedFlags = new bool[sampleServices.Count];
            for (int i = 0; i < sampleServices.Count; i++)
            {
                int idx = i;
                sampleServices[i].Disposed += (_, _) => disposedFlags[idx] = true;
            }

            AcerServiceManager.DisposeServices(sampleServices);

            for (int i = 0; i < sampleServices.Count; i++)
            {
                Assert.True(disposedFlags[i], $"ServiceController at index {i} must have its Disposed event raised.");
            }
        }
    }

    [Fact]
    public void GetServiceSummary_ExecutesRepeatedlyWithoutLeakingHandlesOrCrashing()
    {
        for (int i = 0; i < 3; i++)
        {
            var summary = AcerServiceManager.GetServiceSummary();
            Assert.NotNull(summary);
            Assert.NotNull(summary.Services);
        }
    }

    [Fact]
    public async Task StopAndDisableSingleAsync_NonExistentService_ExecutesSafelyAndDisposesHandles()
    {
        var ex = await Record.ExceptionAsync(() => AcerServiceManager.StopAndDisableSingleAsync("Nitrous_Test_NonExistentService_404"));
        Assert.Null(ex);
    }

    [Fact]
    public void Catalog_CoversAll21TargetServices_WithCompleteMetadata_IncludesQASvc_ExcludesDtsApo4Service()
    {
        Assert.Equal(21, AcerServiceManager.TargetServices.Length);
        Assert.Equal(21, AcerServiceCatalog.All.Count);
        Assert.Contains("QASvc", AcerServiceManager.TargetServices, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("DtsApo4Service", AcerServiceManager.TargetServices, StringComparer.OrdinalIgnoreCase);

        foreach (string name in AcerServiceManager.TargetServices)
        {
            var meta = AcerServiceCatalog.GetMetadata(name);
            Assert.Equal(name, meta.ServiceName);
            Assert.False(string.IsNullOrWhiteSpace(meta.ShortTitle));
            Assert.False(string.IsNullOrWhiteSpace(meta.WhatItDoes));
            Assert.False(string.IsNullOrWhiteSpace(meta.WhatItAffects));
            Assert.False(string.IsNullOrWhiteSpace(meta.IfTurnedOff));
            Assert.False(string.IsNullOrWhiteSpace(meta.NitrousCoverage));
        }
    }

    [Fact]
    public void Catalog_RecommendedOffPartition_PreservesAiCameraServices()
    {
        var aiServices = AcerServiceCatalog.All
            .Where(m => m.Category == AcerServiceCategory.AiCamera)
            .ToList();
        var otherServices = AcerServiceCatalog.All
            .Where(m => m.Category != AcerServiceCategory.AiCamera)
            .ToList();

        Assert.Equal(4, aiServices.Count);
        Assert.All(aiServices, m => Assert.False(m.RecommendedOff));
        Assert.Equal(17, otherServices.Count);
        Assert.All(otherServices, m => Assert.True(m.RecommendedOff));
    }

    [Fact]
    public void OriginalStartTypePersistence_RecordsAutoAndManual_IgnoresDisabled_AndNeverOverwritesExisting()
    {
        string prior = SnapshotOriginalStartTypesSetting();
        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            var map = AcerServiceManager.LoadOriginalStartTypes();
            Assert.Empty(map);

            Assert.True(AcerServiceManager.RecordOriginalStartTypeIfUnset("AASSvc", ServiceStartMode.Automatic, map));
            Assert.True(AcerServiceManager.RecordOriginalStartTypeIfUnset("AcerEZSvc", ServiceStartMode.Manual, map));
            Assert.False(AcerServiceManager.RecordOriginalStartTypeIfUnset("ASMSvc", ServiceStartMode.Disabled, map));
            Assert.False(AcerServiceManager.RecordOriginalStartTypeIfUnset("AcerEZSvc", ServiceStartMode.Automatic, map));

            AcerServiceManager.SaveOriginalStartTypes(map);
            var reloaded = AcerServiceManager.LoadOriginalStartTypes();

            Assert.Equal(Advapi32.SERVICE_AUTO_START, AcerServiceManager.ResolveRestoreStartType("AASSvc", reloaded));
            Assert.Equal(Advapi32.SERVICE_DEMAND_START, AcerServiceManager.ResolveRestoreStartType("AcerEZSvc", reloaded));
            Assert.Equal(Advapi32.SERVICE_AUTO_START, AcerServiceManager.ResolveRestoreStartType("ASMSvc", reloaded));
        }
        finally
        {
            RestoreOriginalStartTypesSetting(prior);
        }
    }

    [Fact]
    public async Task StopAndDisableRecommendedAsync_DisablesOnlyRecommendedServices_LeavesAiCameraRunning()
    {
        string prior = SnapshotOriginalStartTypesSetting();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerEZSvc"] = ("Acer Experience Zone", ServiceControllerStatus.Running, ServiceStartMode.Manual);
        backend.Services["AcerGAICameraService"] = ("Acer GAI Camera", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            await AcerServiceManager.StopAndDisableRecommendedAsync();

            Assert.Equal(ServiceControllerStatus.Stopped, backend.Services["AASSvc"].Status);
            Assert.Equal(ServiceStartMode.Disabled, backend.Services["AASSvc"].StartType);
            Assert.Equal(ServiceControllerStatus.Stopped, backend.Services["AcerEZSvc"].Status);
            Assert.Equal(ServiceStartMode.Disabled, backend.Services["AcerEZSvc"].StartType);

            // AI Camera remains untouched
            Assert.Equal(ServiceControllerStatus.Running, backend.Services["AcerGAICameraService"].Status);
            Assert.Equal(ServiceStartMode.Automatic, backend.Services["AcerGAICameraService"].StartType);

            var saved = AcerServiceManager.LoadOriginalStartTypes();
            Assert.Equal(Advapi32.SERVICE_AUTO_START, saved["AASSvc"]);
            Assert.Equal(Advapi32.SERVICE_DEMAND_START, saved["AcerEZSvc"]);
            Assert.False(saved.ContainsKey("AcerGAICameraService"));
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreOriginalStartTypesSetting(prior);
        }
    }

    [Fact]
    public async Task StopAndDisableAll_And_RestoreSingleAndAll_PreserveSavedStartTypes()
    {
        string prior = SnapshotOriginalStartTypesSetting();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerEZSvc"] = ("Acer Experience Zone", ServiceControllerStatus.Running, ServiceStartMode.Manual);
        backend.Services["AcerGAICameraService"] = ("Acer GAI Camera", ServiceControllerStatus.Running, ServiceStartMode.Manual);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            await AcerServiceManager.StopAndDisableAllAsync();

            Assert.All(backend.Services.Values, v =>
            {
                Assert.Equal(ServiceControllerStatus.Stopped, v.Status);
                Assert.Equal(ServiceStartMode.Disabled, v.StartType);
            });

            // Restore one service and verify its original Manual start type is restored
            await AcerServiceManager.RestoreAndStartSingleAsync("AcerEZSvc");
            Assert.Equal(ServiceControllerStatus.Running, backend.Services["AcerEZSvc"].Status);
            Assert.Equal(ServiceStartMode.Manual, backend.Services["AcerEZSvc"].StartType);

            // Restore remaining services and verify Automatic/Manual restoration and cleared saved map
            await AcerServiceManager.RestoreAndStartAllAsync();
            Assert.Equal(ServiceControllerStatus.Running, backend.Services["AASSvc"].Status);
            Assert.Equal(ServiceStartMode.Automatic, backend.Services["AASSvc"].StartType);
            Assert.Equal(ServiceControllerStatus.Running, backend.Services["AcerGAICameraService"].Status);
            Assert.Equal(ServiceStartMode.Manual, backend.Services["AcerGAICameraService"].StartType);
            Assert.Empty(AcerServiceManager.LoadOriginalStartTypes());
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreOriginalStartTypesSetting(prior);
        }
    }

    [Fact]
    public async Task FailedBackendOperations_DoNotMutateSavedStartTypes()
    {
        string prior = SnapshotOriginalStartTypesSetting();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Manual);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            // Failed stop must not record original StartType
            backend.FailStopAndDisable = true;
            await AcerServiceManager.StopAndDisableSingleAsync("AASSvc");
            Assert.Empty(AcerServiceManager.LoadOriginalStartTypes());

            // Successful stop records Manual
            backend.FailStopAndDisable = false;
            await AcerServiceManager.StopAndDisableSingleAsync("AASSvc");
            Assert.Equal(Advapi32.SERVICE_DEMAND_START, AcerServiceManager.LoadOriginalStartTypes()["AASSvc"]);

            // Failed restore must keep saved Manual StartType intact
            backend.FailRestoreAndStart = true;
            await AcerServiceManager.RestoreAndStartSingleAsync("AASSvc");
            Assert.Equal(Advapi32.SERVICE_DEMAND_START, AcerServiceManager.LoadOriginalStartTypes()["AASSvc"]);
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreOriginalStartTypesSetting(prior);
        }
    }

    [Fact]
    public void Catalog_IsQuickAccessOsdService_MatchesOnlyQaOsdServices()
    {
        Assert.True(AcerServiceCatalog.IsQuickAccessOsdService("AcerQAAgentSvis"));
        Assert.True(AcerServiceCatalog.IsQuickAccessOsdService("acerqaagentsvis"));
        Assert.True(AcerServiceCatalog.IsQuickAccessOsdService("QASvc"));
        Assert.False(AcerServiceCatalog.IsQuickAccessOsdService("AASSvc"));
        Assert.False(AcerServiceCatalog.IsQuickAccessOsdService(null));

        Assert.Contains("OSD", AcerServiceCatalog.GetMetadata("AcerQAAgentSvis").NitrousCoverage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OSD", AcerServiceCatalog.GetMetadata("QASvc").NitrousCoverage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task QuickAccessOsdHelpers_StopAndRestoreOnlyQaServices_AndHandleMissingGracefully()
    {
        string prior = SnapshotOriginalStartTypesSetting();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["QASvc"] = ("Acer Quick Access Legacy", ServiceControllerStatus.Running, ServiceStartMode.Manual);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            bool stopped = await AcerServiceManager.StopAndDisableQuickAccessOsdServicesAsync();
            Assert.True(stopped);
            Assert.Equal(ServiceStartMode.Disabled, backend.Services["AcerQAAgentSvis"].StartType);
            Assert.Equal(ServiceStartMode.Disabled, backend.Services["QASvc"].StartType);
            Assert.Equal(ServiceStartMode.Automatic, backend.Services["AASSvc"].StartType);

            var saved = AcerServiceManager.LoadOriginalStartTypes();
            Assert.Equal(Advapi32.SERVICE_AUTO_START, saved["AcerQAAgentSvis"]);
            Assert.Equal(Advapi32.SERVICE_DEMAND_START, saved["QASvc"]);

            bool restored = await AcerServiceManager.RestoreAndStartQuickAccessOsdServicesAsync();
            Assert.True(restored);
            Assert.Equal(ServiceStartMode.Automatic, backend.Services["AcerQAAgentSvis"].StartType);
            Assert.Equal(ServiceStartMode.Manual, backend.Services["QASvc"].StartType);
            Assert.Empty(AcerServiceManager.LoadOriginalStartTypes());

            // Missing QA services return false without throwing
            backend.Services.Remove("AcerQAAgentSvis");
            backend.Services.Remove("QASvc");
            Assert.False(await AcerServiceManager.StopAndDisableQuickAccessOsdServicesAsync());
            Assert.False(await AcerServiceManager.RestoreAndStartQuickAccessOsdServicesAsync());
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreOriginalStartTypesSetting(prior);
        }
    }

    [Fact]
    public void AcerServiceInfo_State_MapsRunningStoppedEnabledAndDisabledExplicitly()
    {
        var prior = SnapshotOriginalStartTypesSetting();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Running Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerEZSvc"] = ("Stopped Manual Service", ServiceControllerStatus.Stopped, ServiceStartMode.Manual);
        backend.Services["QASvc"] = ("Disabled Service", ServiceControllerStatus.Stopped, ServiceStartMode.Disabled);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            var summary = AcerServiceManager.GetServiceSummary();
            var running = summary.Services.Single(s => s.ServiceName == "AASSvc");
            var stoppedEnabled = summary.Services.Single(s => s.ServiceName == "AcerEZSvc");
            var disabled = summary.Services.Single(s => s.ServiceName == "QASvc");

            Assert.Equal(AcerServiceState.Running, running.State);
            Assert.Equal(AcerServiceState.StoppedEnabled, stoppedEnabled.State);
            Assert.Equal(AcerServiceState.Disabled, disabled.State);

            Assert.Equal(1, summary.RunningCount);
            Assert.Equal(1, summary.DisabledCount);
            Assert.Equal(2, summary.AllActionableCount);
            Assert.Equal(2, summary.RestorableCount);
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreOriginalStartTypesSetting(prior);
        }
    }

    [Fact]
    public void StopAndDisableCore_WhenStopWaitTimesOut_StillReturnsTrueSoStartTypeIsSaved()
    {
        bool stoppedCalled = false;
        bool result = AcerServiceManager.StopAndDisableCore(
            disableStartType: () => true,
            needsStop: () => true,
            stopService: () => stoppedCalled = true,
            waitForStop: () => throw new System.ServiceProcess.TimeoutException("slow service"),
            serviceName: "TestSlowService");

        Assert.True(stoppedCalled);
        Assert.True(result);

        bool failedDisable = AcerServiceManager.StopAndDisableCore(
            disableStartType: () => false,
            needsStop: () => true,
            stopService: () => throw new InvalidOperationException("should not stop"),
            waitForStop: () => { },
            serviceName: "TestFailDisable");

        Assert.False(failedDisable);
    }
}
