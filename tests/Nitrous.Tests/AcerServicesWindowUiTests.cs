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
            if (!Services.TryGetValue(serviceName, out var entry)) return false;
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
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindFirstDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }
}
