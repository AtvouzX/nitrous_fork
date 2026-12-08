using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Nitrous.Interop;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Views;
using Xunit;
using Application = System.Windows.Application;

namespace Nitrous.Tests;

public class AcerServicesWindowUiTests
{
    private sealed class FakeAcerServiceBackend : IAcerServiceBackend
    {
        public readonly Dictionary<string, (string DisplayName, ServiceControllerStatus Status, ServiceStartMode StartType)> Services =
            new(StringComparer.OrdinalIgnoreCase);

        public int StopCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public bool FailStopAndDisable { get; set; }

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
            StopCalls++;
            if (FailStopAndDisable || !Services.TryGetValue(serviceName, out var entry)) return false;
            Services[serviceName] = (entry.DisplayName, ServiceControllerStatus.Stopped, ServiceStartMode.Disabled);
            return true;
        }

        public bool RestoreAndStart(string serviceName, uint startType)
        {
            RestoreCalls++;
            if (!Services.TryGetValue(serviceName, out var entry)) return false;
            var mode = startType == Advapi32.SERVICE_DEMAND_START
                ? ServiceStartMode.Manual
                : ServiceStartMode.Automatic;
            Services[serviceName] = (entry.DisplayName, ServiceControllerStatus.Running, mode);
            return true;
        }
    }

    private static void RunInSta(Action action)
    {
        Exception? ex = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current == null)
                {
                    new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                action();
            }
            catch (Exception e)
            {
                ex = e;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (ex != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
        }
    }

    [Fact]
    public void AcerServicesWindow_IgniteShell_HasChamferGeometryAndAllTokensResolve()
    {
        RunInSta(() =>
        {
            using var vm = new DashboardViewModel();
            var window = new AcerServicesWindow(vm);
            try
            {
                window.Show();

                Assert.NotNull(window.WindowRoot.Clip);
                var clip = Assert.IsType<PathGeometry>(window.WindowRoot.Clip);
                Assert.Single(clip.Figures);
                Assert.True(clip.Figures[0].IsClosed);

                Assert.NotNull(window.WindowShellFrame.Data);
                Assert.IsType<PathGeometry>(window.WindowShellFrame.Data);

                string[] requiredTokens =
                {
                    "Steel950Brush",
                    "Steel900Brush",
                    "Steel850Brush",
                    "Steel800Brush",
                    "Steel700Brush",
                    "Steel600Brush",
                    "Steel500Brush",
                    "Steel400Brush",
                    "Steel300Brush",
                    "Steel200Brush",
                    "Steel100Brush",
                    "Ember900Brush",
                    "Ember600Brush",
                    "Ember500Brush",
                    "Ember400Brush",
                    "AlertSuccessBrush",
                    "BorderCardBrush",
                    "MonoFontFamily",
                    "SansFontFamily",
                    "BoolToVis",
                };

                foreach (var key in requiredTokens)
                {
                    Assert.True(window.TryFindResource(key) != null, $"Expected resource '{key}' to resolve in AcerServicesWindow.");
                }

                Assert.NotNull(window.TryFindResource(typeof(System.Windows.Controls.ToolTip)));
                Assert.NotNull(window.FindName("BtnStopRecommended"));
                Assert.NotNull(window.FindName("BtnStopAll"));
                Assert.NotNull(window.FindName("BtnRestoreAll"));
                Assert.NotNull(window.FindName("BtnRefreshServices"));
                Assert.NotNull(window.FindName("ServicesListBox"));
                Assert.NotNull(window.FindName("InspectorPanel"));
                Assert.NotNull(window.FindName("BtnToggleSelectedService"));
                Assert.Equal(
                    System.Windows.Controls.ScrollBarVisibility.Hidden,
                    System.Windows.Controls.ScrollViewer.GetVerticalScrollBarVisibility(window.ServicesListBox));
                Assert.Equal(
                    System.Windows.Controls.ScrollBarVisibility.Hidden,
                    window.InspectorScrollViewer.VerticalScrollBarVisibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void AcerServicesWindow_MasterDetailAndEmptyState_BindCleanly()
    {
        string prior = SettingsManager.GetString(AcerServiceManager.OriginalStartTypesSettingKey, string.Empty);
        var backend = new FakeAcerServiceBackend();

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                var window = new AcerServicesWindow(vm);
                try
                {
                    // Empty state
                    vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());
                    Assert.False(vm.HasDetectedAcerServices);
                    Assert.Equal(Visibility.Visible, vm.NoAcerServicesVisibility);
                    Assert.Null(vm.SelectedAcerService);
                    Assert.Equal("No Acer services found", vm.AcerServicesStatusText);

                    // Populated state
                    backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
                    backend.Services["AcerGAICameraService"] = ("Acer GAI Camera", ServiceControllerStatus.Stopped, ServiceStartMode.Disabled);
                    vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                    Assert.True(vm.HasDetectedAcerServices);
                    Assert.Equal(Visibility.Collapsed, vm.NoAcerServicesVisibility);
                    Assert.Equal(2, vm.AcerServicesList.Count);
                    Assert.NotNull(vm.SelectedAcerService);
                    Assert.Equal("AASSvc", vm.SelectedAcerService!.ServiceName);
                    Assert.Equal("1 running · 1 disabled", vm.AcerServicesStatusText);

                    vm.SelectedAcerService = vm.AcerServicesList[1];
                    Assert.Equal("AcerGAICameraService", vm.SelectedAcerService.ServiceName);
                    Assert.False(vm.SelectedAcerService.Metadata.RecommendedOff);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            if (string.IsNullOrEmpty(prior)) SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            else SettingsManager.Save(AcerServiceManager.OriginalStartTypesSettingKey, prior);
        }
    }

    [Fact]
    public void AcerServicesWindow_StopAllConfirmation_RequiresExplicitConfirmBeforeStopping()
    {
        string prior = SettingsManager.GetString(AcerServiceManager.OriginalStartTypesSettingKey, string.Empty);
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerGAICameraService"] = ("Acer GAI Camera", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            using var vm = new DashboardViewModel();
            vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

            // Request shows confirmation without calling backend
            vm.RequestStopAllAcerServicesCommand.Execute(null);
            Assert.True(vm.IsStopAllConfirmVisible);
            Assert.Contains("AI Camera", vm.StopAllConfirmMessage);
            Assert.Equal(0, backend.StopCalls);

            // Cancel hides confirmation without calling backend
            vm.CancelStopAllAcerServicesCommand.Execute(null);
            Assert.False(vm.IsStopAllConfirmVisible);
            Assert.Equal(0, backend.StopCalls);
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            if (string.IsNullOrEmpty(prior)) SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            else SettingsManager.Save(AcerServiceManager.OriginalStartTypesSettingKey, prior);
        }
    }

    [Fact]
    public async Task AcerServicesWindow_SingleToggleAndRecommendedPreset_UpdateViaBackendSeam()
    {
        string prior = SettingsManager.GetString(AcerServiceManager.OriginalStartTypesSettingKey, string.Empty);
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerEZSvc"] = ("Acer Experience Zone", ServiceControllerStatus.Running, ServiceStartMode.Manual);
        backend.Services["AcerGAICameraService"] = ("Acer GAI Camera", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            using var vm = new DashboardViewModel();
            await vm.RefreshAcerServicesAsync();
            Assert.Equal(3, vm.AcerServicesRunningCount);
            Assert.Equal(2, vm.AcerServicesRecommendedActionableCount);

            // Recommended preset stops AASSvc + AcerEZSvc, preserves AI Camera
            await AcerServiceManager.StopAndDisableRecommendedAsync();
            await vm.RefreshAcerServicesAsync();
            Assert.Equal(1, vm.AcerServicesRunningCount);
            Assert.Equal(2, vm.AcerServicesDisabledCount);
            Assert.False(vm.CanStopRecommended);
            Assert.True(vm.CanStopAll);
            Assert.True(vm.CanRestoreAll);

            // Re-enable single disabled service and verify original Manual StartType returns
            await AcerServiceManager.RestoreAndStartSingleAsync("AcerEZSvc");
            await vm.RefreshAcerServicesAsync();
            Assert.Equal(2, vm.AcerServicesRunningCount);
            Assert.Equal(ServiceStartMode.Manual, backend.Services["AcerEZSvc"].StartType);
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            if (string.IsNullOrEmpty(prior)) SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            else SettingsManager.Save(AcerServiceManager.OriginalStartTypesSettingKey, prior);
        }
    }

    [Fact]
    public void SettingsPageView_ExposesManageButtonWithoutLegacyPopup_AndDashboardDocksServicesWindow()
    {
        string prior = SettingsManager.GetString(AcerServiceManager.OriginalStartTypesSettingKey, string.Empty);
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                var settingsView = new SettingsPageView();
                Assert.NotNull(settingsView.FindName("BtnAcerServicesRow"));
                Assert.NotNull(settingsView.FindName("BtnManageAcerServices"));
                Assert.Null(settingsView.FindName("BtnAcerServicesDetails"));
                Assert.Null(FindFirstDescendant<Popup>(settingsView));

                var dashboard = new NitrousDashboard();
                dashboard.Left = 1200;
                dashboard.Top = 200;
                try
                {
                    new System.Windows.Interop.WindowInteropHelper(dashboard).EnsureHandle();
                    dashboard.Show();
                    dashboard.OpenAcerServicesManager();
                    Assert.True(dashboard.IsServicesWindowOpen);
                    Assert.True(dashboard.IsCompanionDialogOpen);

                    // Re-invoking reuses the active window without throwing
                    dashboard.OpenAcerServicesManager();
                    Assert.True(dashboard.IsServicesWindowOpen);

                    dashboard.CloseAcerServicesManagerForTesting();
                    Assert.False(dashboard.IsServicesWindowOpen);
                    Assert.False(dashboard.IsCompanionDialogOpen);
                }
                finally
                {
                    dashboard.Close();
                }
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            if (string.IsNullOrEmpty(prior)) SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            else SettingsManager.Save(AcerServiceManager.OriginalStartTypesSettingKey, prior);
        }
    }

    [Fact]
    public void Dashboard_MultipleCompanionWindows_DoNotStackAtIdenticalPosition()
    {
        RunInSta(() =>
        {
            var dashboard = new NitrousDashboard();
            dashboard.Left = 1400;
            dashboard.Top = 300;
            try
            {
                new System.Windows.Interop.WindowInteropHelper(dashboard).EnsureHandle();
                dashboard.Show();

                dashboard.OpenAcerServicesManager();
                dashboard.OpenCurveEditor();
                var third = new ScenariosWindow((DashboardViewModel)dashboard.DataContext);
                dashboard.PositionCompanionWindow(third);

                Assert.Equal(2, dashboard.OwnedWindows.Count);
                var w1 = dashboard.OwnedWindows[0];
                var w2 = dashboard.OwnedWindows[1];

                Assert.True(w1.Left != w2.Left || w1.Top != w2.Top, "Second companion window must not stack identically on the first.");
                Assert.True(w2.Left != third.Left || w2.Top != third.Top, "Third companion window must not stack identically on the second.");
                Assert.True(w1.Left != third.Left || w1.Top != third.Top, "Third companion window must not stack identically on the first.");
                third.Close();
            }
            finally
            {
                dashboard.Close();
            }
        });
    }

    private static T? FindFirstDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        return FindVisualDescendants<T>(root).FirstOrDefault();
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualDescendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static (int LockKeyOsd, string StartTypes) SnapshotLockKeyAndServiceSettings()
    {
        return (
            SettingsManager.Get(DashboardViewModel.LockKeyOsdSettingKey, 0),
            SettingsManager.GetString(AcerServiceManager.OriginalStartTypesSettingKey, string.Empty));
    }

    private static void RestoreLockKeyAndServiceSettings((int LockKeyOsd, string StartTypes) prior)
    {
        SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, prior.LockKeyOsd);
        if (string.IsNullOrEmpty(prior.StartTypes))
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
        }
        else
        {
            SettingsManager.Save(AcerServiceManager.OriginalStartTypesSettingKey, prior.StartTypes);
        }
    }

    private static void PumpDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static void PumpUntilIdle(DashboardViewModel vm)
    {
        var deadline = Environment.TickCount64 + 3000;
        while (vm.IsOperatingAcerServices && Environment.TickCount64 < deadline)
        {
            PumpBackground();
            Thread.Sleep(5);
        }
        Assert.False(vm.IsOperatingAcerServices, "Timed out waiting for Acer service operation.");

        // Flush any DispatcherPriority.Normal callbacks queued right before IsOperatingAcerServices became false.
        PumpBackground();
    }

    private static void PumpBackground()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void SettingsPageView_And_AcerServicesWindow_ExposeLockKeyOsdControls_AndInspectorVisibilityTracksQaSelection()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["QASvc"] = ("Acer Quick Access Legacy", ServiceControllerStatus.Running, ServiceStartMode.Manual);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                var settingsView = new SettingsPageView { DataContext = vm };
                Assert.NotNull(settingsView.FindName("TogLockKeyOsd"));
                var settingsBanner = Assert.IsType<Nitrous.Ui.Controls.ChamferCard>(settingsView.FindName("LockKeyOsdConfirmBanner"));
                Assert.Equal(System.Windows.Media.Brushes.Transparent, settingsBanner.Background);
                var settingsAutostartBanner = Assert.IsType<Nitrous.Ui.Controls.ChamferCard>(settingsView.FindName("LockKeyOsdAutostartBanner"));
                Assert.Equal(System.Windows.Media.Brushes.Transparent, settingsAutostartBanner.Background);
                Assert.NotNull(settingsView.FindName("BtnEnableStartupForLockKeyOsd"));
                Assert.NotNull(settingsView.FindName("BtnConfirmLockKeyOsd"));
                Assert.NotNull(settingsView.FindName("BtnCancelLockKeyOsd"));

                var window = new AcerServicesWindow(vm);
                try
                {
                    window.Show();
                    PumpDispatcher();
                    Assert.NotNull(window.TryFindResource("ChamferMiniToggleButtonStyle"));
                    var stopAllBanner = Assert.IsType<Nitrous.Ui.Controls.ChamferCard>(window.FindName("StopAllConfirmBanner"));
                    var servicesBanner = Assert.IsType<Nitrous.Ui.Controls.ChamferCard>(window.FindName("LockKeyOsdConfirmBanner"));
                    var inspectorAutostart = Assert.IsType<Nitrous.Ui.Controls.ChamferCard>(window.FindName("InspectorAutostartAdvisory"));
                    Assert.Equal(System.Windows.Media.Brushes.Transparent, stopAllBanner.Background);
                    Assert.Equal(System.Windows.Media.Brushes.Transparent, servicesBanner.Background);
                    Assert.Equal(System.Windows.Media.Brushes.Transparent, inspectorAutostart.Background);
                    Assert.NotNull(window.FindName("BtnInspectorEnableStartup"));
                    var inspectorRow = Assert.IsType<System.Windows.Controls.Border>(window.FindName("InspectorLockKeyOsdRow"));
                    Assert.NotNull(window.FindName("BtnInspectorLockKeyOsd"));

                    vm.SelectedAcerService = vm.AcerServicesList.First(s => s.ServiceName == "AASSvc");
                    PumpDispatcher();
                    Assert.False(vm.IsSelectedServiceQuickAccessOsd);
                    Assert.Equal(Visibility.Collapsed, inspectorRow.Visibility);

                    vm.SelectedAcerService = vm.AcerServicesList.First(s => s.ServiceName == "AcerQAAgentSvis");
                    PumpDispatcher();
                    Assert.True(vm.IsSelectedServiceQuickAccessOsd);
                    Assert.Equal(Visibility.Visible, inspectorRow.Visibility);

                    vm.SelectedAcerService = vm.AcerServicesList.First(s => s.ServiceName == "QASvc");
                    PumpDispatcher();
                    Assert.True(vm.IsSelectedServiceQuickAccessOsd);
                    Assert.Equal(Visibility.Visible, inspectorRow.Visibility);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void LockKeyOsd_ConfirmCancelEnableAndDisableFlows_SyncQuickAccessServices()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["QASvc"] = ("Acer Quick Access Legacy", ServiceControllerStatus.Running, ServiceStartMode.Manual);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                Assert.False(vm.LockKeyOsdEnabled);
                Assert.False(vm.IsLockKeyOsdConfirmVisible);

                // Toggle ON shows confirmation banner without mutating setting or services
                vm.ToggleLockKeyOsdCommand.Execute(null);
                Assert.True(vm.IsLockKeyOsdConfirmVisible);
                Assert.Contains("AcerQAAgentSvis", vm.LockKeyOsdConfirmMessage);
                Assert.False(vm.LockKeyOsdEnabled);
                Assert.Equal(ServiceControllerStatus.Running, backend.Services["AcerQAAgentSvis"].Status);

                // Cancel dismisses banner with no side effects
                vm.CancelEnableLockKeyOsdCommand.Execute(null);
                Assert.False(vm.IsLockKeyOsdConfirmVisible);
                Assert.False(vm.LockKeyOsdEnabled);
                Assert.Equal(ServiceControllerStatus.Running, backend.Services["AcerQAAgentSvis"].Status);

                // Confirm stops & disables QA services (leaving AASSvc untouched) and sets LockKeyOsdEnabled = true
                vm.ToggleLockKeyOsdCommand.Execute(null);
                vm.ConfirmEnableLockKeyOsdCommand.Execute(null);
                PumpUntilIdle(vm);

                Assert.False(vm.IsLockKeyOsdConfirmVisible);
                Assert.True(vm.LockKeyOsdEnabled);
                Assert.Equal(1, SettingsManager.Get(DashboardViewModel.LockKeyOsdSettingKey, 0));
                Assert.Equal(ServiceStartMode.Disabled, backend.Services["AcerQAAgentSvis"].StartType);
                Assert.Equal(ServiceStartMode.Disabled, backend.Services["QASvc"].StartType);
                Assert.Equal(ServiceStartMode.Automatic, backend.Services["AASSvc"].StartType);

                // Toggle OFF disables LockKeyOsd and restores/starts QA services with saved StartTypes
                vm.ToggleLockKeyOsdCommand.Execute(null);
                PumpUntilIdle(vm);

                Assert.False(vm.LockKeyOsdEnabled);
                Assert.Equal(0, SettingsManager.Get(DashboardViewModel.LockKeyOsdSettingKey, 1));
                Assert.Equal(ServiceControllerStatus.Running, backend.Services["AcerQAAgentSvis"].Status);
                Assert.Equal(ServiceStartMode.Automatic, backend.Services["AcerQAAgentSvis"].StartType);
                Assert.Equal(ServiceControllerStatus.Running, backend.Services["QASvc"].Status);
                Assert.Equal(ServiceStartMode.Manual, backend.Services["QASvc"].StartType);
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void AcerServiceActions_TwoWaySyncLockKeyOsd_OnlyWhenQaOsdServicesPresent()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                // 1. Single-service stop on AcerQAAgentSvis auto-enables LockKeyOsd
                vm.ToggleSingleAcerServiceCommand.Execute("AcerQAAgentSvis");
                PumpUntilIdle(vm);
                Assert.True(vm.LockKeyOsdEnabled);

                // 2. Single-service restore on AcerQAAgentSvis auto-disables LockKeyOsd
                vm.ToggleSingleAcerServiceCommand.Execute("AcerQAAgentSvis");
                PumpUntilIdle(vm);
                Assert.False(vm.LockKeyOsdEnabled);

                // 3. Stop Recommended auto-enables LockKeyOsd when QA service is present
                vm.StopRecommendedAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.True(vm.LockKeyOsdEnabled);

                // 4. Restore All auto-disables LockKeyOsd when QA service is present
                vm.RestoreAllAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.False(vm.LockKeyOsdEnabled);

                // 5. Stop All auto-enables LockKeyOsd when QA service is present
                vm.RequestStopAllAcerServicesCommand.Execute(null);
                Assert.True(vm.IsStopAllConfirmVisible);
                vm.ConfirmStopAllAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.True(vm.LockKeyOsdEnabled);

                // 6. When no QA service exists, stopping/restoring unrelated services does not mutate LockKeyOsd
                backend.Services.Remove("AcerQAAgentSvis");
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());
                SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
                vm.SyncLockKeyOsdState();
                Assert.False(vm.LockKeyOsdEnabled);

                vm.RestoreAllAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.False(vm.LockKeyOsdEnabled);

                vm.StopRecommendedAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.False(vm.LockKeyOsdEnabled);
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void LockKeyOsd_WhenQuickAccessStopFails_RemainsDisabledToAvoidDuplicateOsd_AndAllowsWhenNotInstalled()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                backend.FailStopAndDisable = true;

                vm.ToggleLockKeyOsdCommand.Execute(null);
                vm.ConfirmEnableLockKeyOsdCommand.Execute(null);
                PumpUntilIdle(vm);

                Assert.False(vm.LockKeyOsdEnabled);
                Assert.Equal(0, SettingsManager.Get(DashboardViewModel.LockKeyOsdSettingKey, 1));

                vm.ToggleSingleAcerServiceCommand.Execute("AcerQAAgentSvis");
                PumpUntilIdle(vm);
                Assert.False(vm.LockKeyOsdEnabled);

                // When no QA service is installed, user can still enable Lock Key OSD
                backend.Services.Remove("AcerQAAgentSvis");
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());
                vm.ToggleLockKeyOsdCommand.Execute(null);
                vm.ConfirmEnableLockKeyOsdCommand.Execute(null);
                PumpUntilIdle(vm);

                Assert.True(vm.LockKeyOsdEnabled);
                Assert.Equal(1, SettingsManager.Get(DashboardViewModel.LockKeyOsdSettingKey, 0));
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void ServicePrompts_ScopeOwnerProperly_AndOnServicesWindowClosedPreservesSettingsPrompt()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                // Opening from Settings shows Settings banner only and survives AcerServicesWindow close
                vm.ToggleLockKeyOsdCommand.Execute("Settings");
                Assert.True(vm.IsLockKeyOsdConfirmVisible);
                Assert.True(vm.IsSettingsLockKeyOsdConfirmVisible);
                Assert.False(vm.IsServicesWindowLockKeyOsdConfirmVisible);

                vm.OnServicesWindowClosed();
                Assert.True(vm.IsSettingsLockKeyOsdConfirmVisible);

                // Opening from ServicesWindow shows ServicesWindow banner only and clears on close
                vm.ToggleLockKeyOsdCommand.Execute("ServicesWindow");
                Assert.False(vm.IsSettingsLockKeyOsdConfirmVisible);
                Assert.True(vm.IsServicesWindowLockKeyOsdConfirmVisible);

                vm.OnServicesWindowClosed();
                Assert.False(vm.IsLockKeyOsdConfirmVisible);
                Assert.Equal(AcerServicePromptKind.None, vm.ActiveServicePrompt);

                // RequestStopAll replaces any active prompt and clears on close
                vm.ToggleLockKeyOsdCommand.Execute("Settings");
                vm.RequestStopAllAcerServicesCommand.Execute(null);
                Assert.False(vm.IsLockKeyOsdConfirmVisible);
                Assert.True(vm.IsStopAllConfirmVisible);

                vm.OnServicesWindowClosed();
                Assert.False(vm.IsStopAllConfirmVisible);
                Assert.Equal(AcerServicePromptKind.None, vm.ActiveServicePrompt);
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void AcerServiceActions_WhenTriggeredBeforeInitialScan_SyncLockKeyOsdFromRefreshedState()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                // Do not pre-populate AcerServicesList before executing commands
                using var vm = new DashboardViewModel();
                Assert.Empty(vm.AcerServicesList);

                vm.StopRecommendedAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.True(vm.LockKeyOsdEnabled);

                vm.RestoreAllAcerServicesCommand.Execute(null);
                PumpUntilIdle(vm);
                Assert.False(vm.LockKeyOsdEnabled);
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void LockKeyOsd_AutostartAdvisory_SuppressesBeforeScan_ShowsWhenStartupOff_AndHidesWhenStartupOn()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 1);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                Assert.True(vm.LockKeyOsdEnabled);

                // Unchecked startup task (null) suppresses advisory to prevent startup flicker
                Assert.False(vm.ShowLockKeyOsdAutostartAdvisory);

                // Confirmed Startup OFF + Lock Key OSD ON -> advisory visible
                vm.SetStartupTaskStateForTesting(false);
                Assert.True(vm.ShowLockKeyOsdAutostartAdvisory);

                // Turning Startup ON hides advisory
                vm.SetStartupTaskStateForTesting(true);
                Assert.False(vm.ShowLockKeyOsdAutostartAdvisory);

                // Confirm prompt includes Startup advice only when Startup is not confirmed ON
                SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
                vm.SyncLockKeyOsdState();

                vm.SetStartupTaskStateForTesting(false);
                vm.ToggleLockKeyOsdCommand.Execute("Settings");
                Assert.Contains("Startup", vm.LockKeyOsdConfirmMessage);

                vm.SetStartupTaskStateForTesting(true);
                vm.ToggleLockKeyOsdCommand.Execute("Settings");
                Assert.DoesNotContain("Startup", vm.LockKeyOsdConfirmMessage);
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void AcerServicesWindow_ButtonColors_SimplifiedListAndInspector_MatchSpec()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);
        backend.Services["AcerQAAgentSvis"] = ("Acer Quick Access", ServiceControllerStatus.Stopped, ServiceStartMode.Disabled);

        try
        {
            SettingsManager.Save(DashboardViewModel.LockKeyOsdSettingKey, 0);
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.ApplyAcerServiceSummary(AcerServiceManager.GetServiceSummary());

                var window = new AcerServicesWindow(vm);
                try
                {
                    window.Show();
                    PumpDispatcher();
                    window.WindowRoot.Measure(new System.Windows.Size(880, 660));
                    window.WindowRoot.Arrange(new Rect(0, 0, 880, 660));
                    window.WindowRoot.UpdateLayout();
                    PumpDispatcher();

                    Assert.Equal(Nitrous.Ui.Controls.ChamferButtonVariant.Primary, window.BtnStopRecommended.Variant);
                    Assert.Equal(Nitrous.Ui.Controls.ChamferButtonVariant.Secondary, window.BtnStopAll.Variant);
                    Assert.Equal(Nitrous.Ui.Controls.ChamferButtonVariant.Secondary, window.BtnRestoreAll.Variant);
                    Assert.Equal(Nitrous.Ui.Controls.ChamferButtonVariant.Secondary, window.BtnToggleSelectedService.Variant);

                    var rowToggleStyle = Assert.IsType<Style>(window.TryFindResource("ServiceRowToggleButtonStyle"));
                    var miniToggleStyle = Assert.IsType<Style>(window.TryFindResource("ChamferMiniToggleButtonStyle"));
                    Assert.NotSame(miniToggleStyle, rowToggleStyle);

                    var steel800 = Assert.IsType<SolidColorBrush>(window.TryFindResource("Steel800Brush"));
                    var steel900 = Assert.IsType<SolidColorBrush>(window.TryFindResource("Steel900Brush"));
                    var ember500 = Assert.IsType<SolidColorBrush>(window.TryFindResource("Ember500Brush"));

                    var rowButtons = FindVisualDescendants<System.Windows.Controls.Button>(window.ServicesListBox).ToList();
                    Assert.Equal(2, rowButtons.Count);
                    Assert.All(rowButtons, btn => Assert.Same(rowToggleStyle, btn.Style));

                    var runningBtn = Assert.Single(rowButtons, btn => btn.Tag is true);
                    var runningFrame = Assert.IsType<System.Windows.Shapes.Path>(runningBtn.Template.FindName("MiniFrame", runningBtn));
                    var runningText = Assert.IsType<System.Windows.Controls.TextBlock>(runningBtn.Template.FindName("MiniText", runningBtn));
                    Assert.Equal(steel800.Color, Assert.IsType<SolidColorBrush>(runningFrame.Fill).Color);
                    Assert.NotEqual(ember500.Color, Assert.IsType<SolidColorBrush>(runningFrame.Fill).Color);
                    Assert.Equal("ON", runningText.Text);

                    var stoppedBtn = Assert.Single(rowButtons, btn => btn.Tag is false);
                    var stoppedFrame = Assert.IsType<System.Windows.Shapes.Path>(stoppedBtn.Template.FindName("MiniFrame", stoppedBtn));
                    var stoppedText = Assert.IsType<System.Windows.Controls.TextBlock>(stoppedBtn.Template.FindName("MiniText", stoppedBtn));
                    Assert.Equal(steel900.Color, Assert.IsType<SolidColorBrush>(stoppedFrame.Fill).Color);
                    Assert.Equal("OFF", stoppedText.Text);

                    var listTexts = FindVisualDescendants<System.Windows.Controls.TextBlock>(window.ServicesListBox)
                        .Select(tb => tb.Text)
                        .ToList();
                    Assert.Contains("Acer Agent Service", listTexts);
                    Assert.Contains("AASSvc", listTexts);
                    Assert.DoesNotContain("RUNNING", listTexts);
                    Assert.DoesNotContain("STOPPED", listTexts);
                    Assert.DoesNotContain("AUTOMATIC", listTexts);
                    Assert.DoesNotContain("MANUAL", listTexts);
                    Assert.DoesNotContain("DISABLED", listTexts);

                    var inspectorTexts = FindVisualDescendants<System.Windows.Controls.TextBlock>(window.InspectorScrollViewer)
                        .Select(tb => tb.Text)
                        .ToList();
                    Assert.Contains(vm.SelectedAcerService!.Metadata.WhatItDoes, inspectorTexts);
                    Assert.DoesNotContain("RECOMMENDATION", inspectorTexts);
                    Assert.DoesNotContain("AFFECTS", inspectorTexts);
                    Assert.DoesNotContain("WHEN OFF", inspectorTexts);
                    Assert.DoesNotContain("NITROUS", inspectorTexts);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }

    [Fact]
    public void RefreshAcerServicesAsync_DropsStaleSummaryGeneration()
    {
        var prior = SnapshotLockKeyAndServiceSettings();
        var backend = new FakeAcerServiceBackend();
        backend.Services["AASSvc"] = ("Acer Agent Service", ServiceControllerStatus.Running, ServiceStartMode.Automatic);

        try
        {
            SettingsManager.Delete(AcerServiceManager.OriginalStartTypesSettingKey);
            AcerServiceManager.SetBackendForTesting(backend);

            RunInSta(() =>
            {
                using var vm = new DashboardViewModel();
                vm.RefreshAcerServicesAsync().GetAwaiter().GetResult();
                Assert.Equal(1, vm.AcerServicesTotalCount);
                Assert.Equal(1, vm.AcerServicesRunningCount);

                // Applying a stale generation snapshot must not overwrite newer state
                var stale = new AcerServiceSummary { TotalFound = 99, RunningCount = 99 };
                vm.ApplyAcerServiceSummary(stale, generation: 0);

                Assert.Equal(1, vm.AcerServicesTotalCount);
                Assert.Equal(1, vm.AcerServicesRunningCount);
            });
        }
        finally
        {
            AcerServiceManager.SetBackendForTesting(null);
            RestoreLockKeyAndServiceSettings(prior);
        }
    }
}
