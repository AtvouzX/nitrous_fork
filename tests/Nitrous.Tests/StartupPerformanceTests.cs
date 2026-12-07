using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Xml.Linq;
using Microsoft.Win32;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Styles;
using Xunit;
using Application = System.Windows.Application;

namespace Nitrous.Tests;

public sealed class StartupPerformanceTests : IDisposable
{
    private const string RegPath = @"Software\Nitrous";
    private readonly (string Key, object? OriginalValue)[] _savedRegKeys;

    public StartupPerformanceTests()
    {
        string[] keys =
        {
            "StartupTaskSchemaVersion",
            "LastUpdateCheckUtc",
            "LegacyIfeoPurged_v1",
            "IsEcoSupported",
            "IsTurboSupported"
        };

        using var regKey = Registry.CurrentUser.OpenSubKey(RegPath);
        _savedRegKeys = keys
            .Select(k => (k, regKey?.GetValue(k, null, RegistryValueOptions.DoNotExpandEnvironmentNames)))
            .ToArray();
    }

    public void Dispose()
    {
        NvidiaGpuManager.SetGpuAwakeForTesting(null);
        NvidiaGpuManager.OnInitializeNvApiAttemptForTesting = null;
        AcerCapabilitiesProvider.OnProbeCalledForTesting = null;
        AcerCapabilitiesProvider.Invalidate();

        using var batch = SettingsManager.BeginBatch();
        foreach (var (key, orig) in _savedRegKeys)
        {
            if (orig == null)
            {
                SettingsManager.Delete(key);
            }
            else
            {
                SettingsManager.Save(key, orig);
            }
        }
        SettingsManager.InvalidateCache();
    }

    [Fact]
    public void BuildTrayTaskXml_SetsNormalPriorityAndNoArtificialDelay()
    {
        string xml = StartupManager.BuildTrayTaskXml(@"C:\Program Files\Nitrous\Nitrous.exe");
        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal("5", doc.Descendants(ns + "Priority").Single().Value);
        Assert.Empty(doc.Descendants(ns + "Delay"));
        Assert.Equal("false", doc.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal("false", doc.Descendants(ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.Equal("HighestAvailable", doc.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal(@"C:\Program Files\Nitrous\Nitrous.exe", doc.Descendants(ns + "Command").Single().Value);
    }

    [Fact]
    public void BuildDashboardTaskXml_SetsNormalPriorityAndUiArgument()
    {
        string xml = StartupManager.BuildDashboardTaskXml(@"C:\Tools\Nitrous & Co\Nitrous.exe");
        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal("5", doc.Descendants(ns + "Priority").Single().Value);
        Assert.Equal("--ui", doc.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal(@"C:\Tools\Nitrous & Co\Nitrous.exe", doc.Descendants(ns + "Command").Single().Value);
    }

    [Fact]
    public void UpgradeStartupTaskIfNeeded_WhenOutdatedAndTaskExists_ReRegistersAndPersistsSchemaVersion()
    {
        SettingsManager.Delete(StartupManager.TaskSchemaVersionKey);

        int checkCalls = 0;
        int registerCalls = 0;
        string? registeredExe = null;

        bool upgraded = StartupManager.UpgradeStartupTaskIfNeeded(
            @"C:\Nitrous\Nitrous.exe",
            checkTaskExists: () => { checkCalls++; return true; },
            registerTask: exe => { registerCalls++; registeredExe = exe; return true; });

        Assert.True(upgraded);
        Assert.Equal(1, checkCalls);
        Assert.Equal(1, registerCalls);
        Assert.Equal(@"C:\Nitrous\Nitrous.exe", registeredExe);
        Assert.Equal(
            StartupManager.CurrentTaskSchemaVersion,
            SettingsManager.GetInt(StartupManager.TaskSchemaVersionKey, 0));
    }

    [Fact]
    public void UpgradeStartupTaskIfNeeded_WhenAlreadyCurrent_SkipsCheckAndRegistration()
    {
        SettingsManager.Save(StartupManager.TaskSchemaVersionKey, StartupManager.CurrentTaskSchemaVersion);

        int checkCalls = 0;
        int registerCalls = 0;

        bool upgraded = StartupManager.UpgradeStartupTaskIfNeeded(
            @"C:\Nitrous\Nitrous.exe",
            checkTaskExists: () => { checkCalls++; return true; },
            registerTask: _ => { registerCalls++; return true; });

        Assert.False(upgraded);
        Assert.Equal(0, checkCalls);
        Assert.Equal(0, registerCalls);
    }

    [Fact]
    public void UpgradeStartupTaskIfNeeded_WhenTaskAbsent_MarksCurrentWithoutRegistering()
    {
        SettingsManager.Delete(StartupManager.TaskSchemaVersionKey);

        int checkCalls = 0;
        int registerCalls = 0;

        bool upgraded = StartupManager.UpgradeStartupTaskIfNeeded(
            @"C:\Nitrous\Nitrous.exe",
            checkTaskExists: () => { checkCalls++; return false; },
            registerTask: _ => { registerCalls++; return true; });

        Assert.False(upgraded);
        Assert.Equal(1, checkCalls);
        Assert.Equal(0, registerCalls);
        Assert.Equal(
            StartupManager.CurrentTaskSchemaVersion,
            SettingsManager.GetInt(StartupManager.TaskSchemaVersionKey, 0));
    }

    [Fact]
    public void WaitForHardwareSupport_WhenImmediateSuccess_ReturnsTrueWithoutSleeping()
    {
        int probes = 0;
        var sleeps = new System.Collections.Generic.List<int>();

        bool ok = Program.WaitForHardwareSupport(
            probe: () => { probes++; return true; },
            sleep: ms => sleeps.Add(ms));

        Assert.True(ok);
        Assert.Equal(1, probes);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void WaitForHardwareSupport_WhenReadyOnThirdAttempt_RetriesAndReturnsTrue()
    {
        int probes = 0;
        var sleeps = new System.Collections.Generic.List<int>();

        bool ok = Program.WaitForHardwareSupport(
            probe: () => { probes++; return probes >= 3; },
            sleep: ms => sleeps.Add(ms));

        Assert.True(ok);
        Assert.Equal(3, probes);
        Assert.Equal(new[] { 500, 500 }, sleeps);
    }

    [Fact]
    public void WaitForHardwareSupport_WhenAlwaysUnsupported_StopsAtMaxAttempts()
    {
        int probes = 0;
        var sleeps = new System.Collections.Generic.List<int>();

        bool ok = Program.WaitForHardwareSupport(
            probe: () => { probes++; return false; },
            sleep: ms => sleeps.Add(ms),
            maxAttempts: 5,
            retryDelayMs: 500);

        Assert.False(ok);
        Assert.Equal(5, probes);
        Assert.Equal(new[] { 500, 500, 500, 500 }, sleeps);
    }

    [Fact]
    public void ShouldRunSilentUpdateCheck_Respects24HourIntervalAndClockRollback()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(UpdateManager.ShouldRunSilentUpdateCheck(now, 0L));
        Assert.False(UpdateManager.ShouldRunSilentUpdateCheck(now, now.AddHours(-12).Ticks));
        Assert.True(UpdateManager.ShouldRunSilentUpdateCheck(now, now.AddHours(-24).Ticks));
        Assert.True(UpdateManager.ShouldRunSilentUpdateCheck(now, now.AddHours(1).Ticks));
    }

    [Fact]
    public void PurgeLegacyIfeoIntegrationIfNeeded_RunsOnceThenSkipsSubsequentCalls()
    {
        SettingsManager.Delete(NitroKeyManager.LegacyIfeoPurgedKey);
        int purgeCalls = 0;

        bool first = NitroKeyManager.PurgeLegacyIfeoIntegrationIfNeeded(() => purgeCalls++);
        bool second = NitroKeyManager.PurgeLegacyIfeoIntegrationIfNeeded(() => purgeCalls++);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, purgeCalls);
        Assert.Equal(1, SettingsManager.GetInt(NitroKeyManager.LegacyIfeoPurgedKey, 0));
    }

    [Fact]
    public void NvidiaGpuManager_Constructor_DoesNotInvokeInitializeNvApiEagerly()
    {
        int initAttempts = 0;
        NvidiaGpuManager.SetGpuAwakeForTesting(true);
        NvidiaGpuManager.OnInitializeNvApiAttemptForTesting = () => initAttempts++;

        using var manager = new NvidiaGpuManager();
        Assert.Equal(0, initAttempts);

        manager.EnsureInitialized();
        Assert.Equal(1, initAttempts);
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
    public void SharedResourceDictionary_ReusesParsedDictionaryOnSameStaThread()
    {
        RunInSta(() =>
        {
            SharedResourceDictionary.ClearThreadCacheForTesting();
            var uri = new Uri("pack://application:,,,/Nitrous;component/Ui/Styles/DashboardStyles.xaml", UriKind.Absolute);

            var first = new SharedResourceDictionary { Source = uri };
            var second = new SharedResourceDictionary { Source = uri };

            Assert.Equal(1, SharedResourceDictionary.CacheMissesForTesting);
            Assert.Equal(1, SharedResourceDictionary.CacheHitsForTesting);
            Assert.NotNull(first["Steel900Brush"]);
            Assert.NotNull(second["ActionButtonStyle"]);
            Assert.Same(first.MergedDictionaries[0], second.MergedDictionaries[0]);
        });
    }

    [Fact]
    public void SharedResourceDictionary_IsolatesCacheAcrossSeparateStaThreads()
    {
        const string uriText = "pack://application:,,,/Nitrous;component/Ui/Styles/DashboardStyles.xaml";
        object? brush1 = null;
        object? brush2 = null;

        RunInSta(() =>
        {
            SharedResourceDictionary.ClearThreadCacheForTesting();
            var dict = new SharedResourceDictionary { Source = new Uri(uriText, UriKind.Absolute) };
            brush1 = dict["Steel900Brush"];
        });

        RunInSta(() =>
        {
            SharedResourceDictionary.ClearThreadCacheForTesting();
            var dict = new SharedResourceDictionary { Source = new Uri(uriText, UriKind.Absolute) };
            brush2 = dict["Steel900Brush"];
        });

        Assert.NotNull(brush1);
        Assert.NotNull(brush2);
    }

    [Fact]
    public void NitrousDashboard_InitialConstruction_DoesNotInstantiateCollapsedTabs()
    {
        RunInSta(() =>
        {
            var window = new NitrousDashboard();
            try
            {
                Assert.False(window.IsGpuPageCreated);
                Assert.False(window.IsKeyboardPageCreated);
                Assert.False(window.IsSettingsPageCreated);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void NitrousDashboard_RefreshDashboardState_DoesNotInstantiateCollapsedKeyboardTab()
    {
        RunInSta(() =>
        {
            var window = new NitrousDashboard();
            try
            {
                window.RefreshDashboardState();
                Assert.False(window.IsKeyboardPageCreated);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void NitrousDashboard_NavigateToTab_MaterializesOnlySelectedTab()
    {
        RunInSta(() =>
        {
            var window = new NitrousDashboard();
            try
            {
                window.NavigateToGpu();

                Assert.True(window.IsGpuPageCreated);
                Assert.False(window.IsKeyboardPageCreated);
                Assert.False(window.IsSettingsPageCreated);
                Assert.Equal(Visibility.Visible, window.GpuPage.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task DashboardViewModel_EnsureStartupTaskCheckedAsync_RunsOnlyOnceWhenInvoked()
    {
        using var vm = new DashboardViewModel();
        int probeCalls = 0;
        var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>(
            System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);

        bool Probe()
        {
            Interlocked.Increment(ref probeCalls);
            tcs.TrySetResult(true);
            return true;
        }

        vm.EnsureStartupTaskCheckedAsync(Probe);
        vm.EnsureStartupTaskCheckedAsync(Probe);

        await System.Threading.Tasks.Task.WhenAny(tcs.Task, System.Threading.Tasks.Task.Delay(3000));
        await System.Threading.Tasks.Task.Delay(50);

        Assert.Equal(1, probeCalls);
        Assert.True(vm.RunOnStartup);
    }

    [Fact]
    public void NitrousDashboard_AllTabs_MeasureArrangeAndApplyTemplatesWithoutCrash()
    {
        RunInSta(() =>
        {
            if (Application.Current != null && Application.Current.Resources.MergedDictionaries.Count == 0)
            {
                Application.Current.Resources.MergedDictionaries.Add(new SharedResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Nitrous;component/Ui/Styles/DashboardStyles.xaml", UriKind.Absolute)
                });
            }

            var window = new NitrousDashboard();
            try
            {
                window.Show();
                void LayoutAndExpandComboBoxes(FrameworkElement root)
                {
                    root.ApplyTemplate();
                    root.Measure(new System.Windows.Size(375, 580));
                    root.Arrange(new Rect(0, 0, 375, 580));
                    root.UpdateLayout();
                    window.UpdateLayout();

                    var queue = new System.Collections.Generic.Queue<DependencyObject>();
                    queue.Enqueue(root);
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        if (current is System.Windows.Controls.ComboBox combo)
                        {
                            combo.ApplyTemplate();
                            if (combo.Template?.FindName("PART_Popup", combo) is System.Windows.Controls.Primitives.Popup popup
                                && popup.Child is FrameworkElement popupChild)
                            {
                                popupChild.ApplyTemplate();
                                popupChild.Measure(new System.Windows.Size(375, 580));
                                popupChild.Arrange(new Rect(0, 0, 375, 580));
                            }
                        }

                        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(current);
                        for (int i = 0; i < count; i++)
                        {
                            queue.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(current, i));
                        }
                    }
                }

                window.NavigateToGpu();
                LayoutAndExpandComboBoxes(window.GpuPage);

                window.NavigateToKeyboard();
                LayoutAndExpandComboBoxes(window.KeyboardPage);

                window.NavigateToSettings();
                LayoutAndExpandComboBoxes(window.SettingsPage);

                window.NavigateToDashboard();
                LayoutAndExpandComboBoxes(window.DashPage);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void AcerCapabilities_ReadIdentity_UsesRegistryFastPathWithoutCallingWmiFallback()
    {
        int wmiCalls = 0;

        var identity = AcerCapabilitiesProvider.ReadIdentity(
            registryReader: () => ("Acer", "Nitro ANV14-41", "V1.18"),
            wmiFallback: () => { wmiCalls++; return ("Other", "Other", "Other"); });

        Assert.Equal(0, wmiCalls);
        Assert.Equal(("Acer", "Nitro ANV14-41", "V1.18"), identity);
    }

    [Fact]
    public void AcerCapabilities_ReadIdentity_FallsBackToWmiOnlyForMissingRegistryFields()
    {
        int wmiCalls = 0;

        var identity = AcerCapabilitiesProvider.ReadIdentity(
            registryReader: () => (null, "Nitro ANV14-41", null),
            wmiFallback: () => { wmiCalls++; return ("Acer", "WmiModel", "V1.18"); });

        Assert.Equal(1, wmiCalls);
        Assert.Equal(("Acer", "Nitro ANV14-41", "V1.18"), identity);
    }

    [Fact]
    public void WaitForHardwareSupport_WhenRetrying_InvokesResetBeforeNextAttempt()
    {
        int probes = 0;
        int resets = 0;

        bool ok = Program.WaitForHardwareSupport(
            probe: () => { probes++; return probes == 3; },
            sleep: _ => { },
            onRetry: () => resets++,
            maxAttempts: 5,
            retryDelayMs: 500);

        Assert.True(ok);
        Assert.Equal(3, probes);
        Assert.Equal(2, resets);
    }

    [Fact]
    public void TrayApplication_BuildContextMenu_UsesCachedCapabilityFlagsWithoutProbingCapabilities()
    {
        AcerCapabilitiesProvider.Invalidate();
        int probeCalls = 0;
        AcerCapabilitiesProvider.OnProbeCalledForTesting = () => probeCalls++;
        SettingsManager.Save("IsEcoSupported", 1);
        SettingsManager.Save("IsTurboSupported", 0);

        RunInSta(() =>
        {
            using var tray = new TrayApplication();
            Assert.Equal(0, probeCalls);

            var menu = tray.ContextMenu;
            Assert.NotNull(menu);
            var powerItem = menu!.Items.OfType<System.Windows.Forms.ToolStripMenuItem>()
                .FirstOrDefault(i => i.Text == "Power Profile");
            Assert.NotNull(powerItem);

            var names = powerItem!.DropDownItems.OfType<System.Windows.Forms.ToolStripMenuItem>()
                .Select(i => i.Text)
                .ToList();
            Assert.Contains("Eco", names);
            Assert.Contains("Quiet", names);
            Assert.Contains("Balanced", names);
            Assert.Contains("Performance", names);
            Assert.DoesNotContain("Turbo", names);
        });
    }

    [Fact]
    public void RunHardwareBootGate_WhenSupported_InvokesOnSupportedAndNotOnUnsupported()
    {
        int supportedCalls = 0;
        int unsupportedCalls = 0;

        bool result = TrayApplication.RunHardwareBootGate(
            hardwareCheck: () => true,
            onSupported: () => supportedCalls++,
            onUnsupported: () => unsupportedCalls++,
            CancellationToken.None);

        Assert.True(result);
        Assert.Equal(1, supportedCalls);
        Assert.Equal(0, unsupportedCalls);
    }

    [Fact]
    public void RunHardwareBootGate_WhenUnsupported_InvokesOnUnsupportedAndNotOnSupported()
    {
        int supportedCalls = 0;
        int unsupportedCalls = 0;

        bool result = TrayApplication.RunHardwareBootGate(
            hardwareCheck: () => false,
            onSupported: () => supportedCalls++,
            onUnsupported: () => unsupportedCalls++,
            CancellationToken.None);

        Assert.False(result);
        Assert.Equal(0, supportedCalls);
        Assert.Equal(1, unsupportedCalls);
    }

    [Fact]
    public void RunHardwareBootGate_WhenCancelled_SkipsCallbacksAndReturnsFalse()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        int probeCalls = 0;
        int supportedCalls = 0;
        int unsupportedCalls = 0;

        bool result = TrayApplication.RunHardwareBootGate(
            hardwareCheck: () => { probeCalls++; return true; },
            onSupported: () => supportedCalls++,
            onUnsupported: () => unsupportedCalls++,
            cts.Token);

        Assert.False(result);
        Assert.Equal(0, probeCalls);
        Assert.Equal(0, supportedCalls);
        Assert.Equal(0, unsupportedCalls);
    }

    [Fact]
    public void Program_RunDashboardUi_IsNoInliningToKeepWpfOutOfTrayEntry()
    {
        var method = typeof(Program).GetMethod(
            "RunDashboardUi",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        Assert.NotNull(method);
        Assert.True(
            (method!.MethodImplementationFlags & System.Reflection.MethodImplAttributes.NoInlining) != 0,
            "RunDashboardUi must be NoInlining so Tray Main() never JIT-loads WPF assemblies.");
    }

    [Fact]
    public void WaitForShellTrayWindow_WhenShellAlreadyReady_ReturnsTrueWithoutSleeping()
    {
        int checks = 0;
        var sleeps = new System.Collections.Generic.List<int>();

        bool ok = TrayApplication.WaitForShellTrayWindow(
            isShellReady: () => { checks++; return true; },
            sleep: ms => sleeps.Add(ms),
            token: CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(1, checks);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void WaitForShellTrayWindow_WhenExplorerWarmsUp_RetriesUntilReady()
    {
        int checks = 0;
        var sleeps = new System.Collections.Generic.List<int>();

        bool ok = TrayApplication.WaitForShellTrayWindow(
            isShellReady: () => { checks++; return checks >= 3; },
            sleep: ms => sleeps.Add(ms),
            token: CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(3, checks);
        Assert.Equal(new[] { 200, 200 }, sleeps);
    }

    [Fact]
    public void WaitForShellTrayWindow_WhenCancelled_StopsImmediately()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        int checks = 0;
        var sleeps = new System.Collections.Generic.List<int>();

        bool ok = TrayApplication.WaitForShellTrayWindow(
            isShellReady: () => { checks++; return true; },
            sleep: ms => sleeps.Add(ms),
            token: cts.Token);

        Assert.False(ok);
        Assert.Equal(0, checks);
        Assert.Empty(sleeps);
    }
}
