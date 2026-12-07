using System;
using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Nitrous.Interop;
using Nitrous.Managers;
using Nitrous.Ui;

namespace Nitrous;

static class Program
{
    private static long _processStartTimestamp;
    internal static long ProcessStartTimestamp =>
        Volatile.Read(ref _processStartTimestamp) is > 0 and var ts ? ts : Stopwatch.GetTimestamp();

    internal static void MarkProcessStartTimestamp() =>
        Volatile.Write(ref _processStartTimestamp, Stopwatch.GetTimestamp());

    private static Mutex? mutex = null;
    public const string AppMutexName = "Nitrous_SingleInstance_Mutex_Lock";

    public const string DashboardMutexName = @"Local\Nitrous_Dashboard_SingleInstance_Mutex";
    public const string DashboardEventName = @"Local\Nitrous_ShowDashboard_Event";
    public const string UiToTraySettingsEventName = @"Local\Nitrous_UiToTray_Settings_Event";
    public const string TrayToUiSettingsEventName = @"Local\Nitrous_TrayToUi_Settings_Event";


    [STAThread]
    static void Main(string[] args)
    {
        MarkProcessStartTimestamp();

        // Parse CLI flags early
        bool isDebugArg = false;
        bool hasUiFlag = false;
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--debug", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-d", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--verbose", StringComparison.OrdinalIgnoreCase))
            {
                isDebugArg = true;
            }
            else if (string.Equals(arg, "--ui", StringComparison.Ordinal))
            {
                hasUiFlag = true;
            }
        }

        // Check if launched via IFEO debugger
        // When launched by IFEO, args[0] is the path of the intercepted binary (e.g., PSLauncher.exe, NSLauncher.exe, NitroSense.exe)
        bool isIfeoLaunch = false;
        if (!hasUiFlag && args.Length > 0)
        {
            try
            {
                string cleanArg = args[0].Trim('"', ' ');
                string arg0Name = Path.GetFileName(cleanArg);
                foreach (var exe in NitroKeyManager.AcerSenseExecutables)
                {
                    if (string.Equals(arg0Name, exe, StringComparison.OrdinalIgnoreCase))
                    {
                        isIfeoLaunch = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Error evaluating IFEO launch arg: {ex.Message}", "Program");
            }
        }

        bool isUiMode = hasUiFlag || isIfeoLaunch;

        // Start Multicore JIT BEFORE touching WinForms or WPF types
        TryStartMulticoreJit(isUiMode ? "ui.jit" : "tray.jit");
        TryBoostBootPriority();

        // Global crash and unobserved task exception traps
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            LogManager.Error("Fatal unhandled AppDomain exception", e.ExceptionObject as Exception, "CrashHandler");
            TryResetTrayFansOnCrash();
        };

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            LogManager.Error("Unobserved Task exception", e.Exception, "TaskScheduler");
            e.SetObserved();
        };

        // 1. TRANSIENT UI MODE: Run the dashboard directly (NoInlining keeps WPF assemblies out of Tray startup)
        if (isUiMode)
        {
            RunDashboardUi(isDebugArg);
            return;
        }

        // 2. BACKGROUND ENGINE MODE: Runs purely in the system tray
        RunTrayEngine(args, isDebugArg);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TryResetTrayFansOnCrash()
    {
        if (TrayApplication.Instance != null)
        {
            TrayApplication.TriggerExitFanReset();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunDashboardUi(bool isDebugArg)
    {
        LogManager.Initialize(isUiProcess: true, forceDebug: isDebugArg ? true : null);
        SettingsManager.SetProcessRole(isUiProcess: true);
        EnsureTrayRunning();

        // Strictly enforce single-instance Dashboard UI via named mutex
        using var uiMutex = new Mutex(true, DashboardMutexName, out bool isOnlyUiInstance);
        if (!isOnlyUiInstance)
        {
            LogManager.Info("Another UI process is already active. Signaling existing dashboard.", "Program");
            SignalExistingDashboard();
            return;
        }

        // Create named event to listen for subsequent activation signals (e.g. repeated Nitro button presses)
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, DashboardEventName);

        // Create named event to listen for settings sync signals from Tray
        using var syncEvent = new EventWaitHandle(false, EventResetMode.AutoReset, TrayToUiSettingsEventName);

        // Enforce software rendering for WPF UI to ensure the dashboard process NEVER
        // creates Direct3D devices on the discrete NVIDIA GPU or prevents D3Cold sleep.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        var app = new System.Windows.Application();
        app.Resources.MergedDictionaries.Add(new Nitrous.Ui.Styles.SharedResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Nitrous;component/Ui/Styles/DashboardStyles.xaml", UriKind.Absolute)
        });
        app.DispatcherUnhandledException += (s, e) =>
        {
            LogManager.Error("Unhandled WPF UI Dispatcher exception", e.Exception, "WpfDispatcher");
        };

        var dashboard = new NitrousDashboard();

        // Register background wait on the threadpool with zero CPU/thread polling overhead
        var waitHandleReg = ThreadPool.RegisterWaitForSingleObject(showEvent, (state, timedOut) =>
        {
            dashboard.Dispatcher.BeginInvoke(new Action(() =>
            {
                dashboard.RestoreAndActivate();
            }));
        }, null, Timeout.Infinite, false);

        var syncHandleReg = ThreadPool.RegisterWaitForSingleObject(syncEvent, (state, timedOut) =>
        {
            LogManager.SyncSettings();
            dashboard.Dispatcher.BeginInvoke(new Action(() =>
            {
                dashboard.RefreshDashboardState();
                if (dashboard.DataContext is DashboardViewModel vm)
                {
                    vm.SyncSettings();
                }
            }));
        }, null, Timeout.Infinite, false);

        try
        {
            app.Run(dashboard);
        }
        finally
        {
            waitHandleReg.Unregister(null);
            syncHandleReg.Unregister(null);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunTrayEngine(string[] args, bool isDebugArg)
    {
        LogManager.Initialize(isUiProcess: false, forceDebug: isDebugArg ? true : null);
        SettingsManager.SetProcessRole(isUiProcess: false);

        AppDomain.CurrentDomain.ProcessExit += (s, e) =>
        {
            TrayApplication.TriggerExitFanReset();
        };

        bool hasReplacedBinary = File.Exists((Environment.ProcessPath ?? Application.ExecutablePath) + ".old");
        bool isRestartOrUpdate = hasReplacedBinary || Array.Exists(args, a =>
            string.Equals(a, "--updated", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--restart", StringComparison.OrdinalIgnoreCase));

        mutex = new Mutex(true, AppMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (isRestartOrUpdate)
            {
                LogManager.Info("Restart/Update detected; waiting for previous instance to exit...", "Program");
                TerminatePreviousInstances();
                try
                {
                    bool acquired = mutex.WaitOne(TimeSpan.FromSeconds(5), false);
                    if (!acquired)
                    {
                        LogManager.Warn("Timed out waiting for previous Nitrous instance to release mutex.", "Program");
                        SignalExistingDashboard();
                        return;
                    }
                }
                catch (AbandonedMutexException)
                {
                    LogManager.Info("Previous instance exited (abandoned mutex acquired).", "Program");
                }
            }
            else
            {
                LogManager.Info("Tray engine is already running. Signaling existing dashboard.", "Program");
                SignalExistingDashboard();
                return;
            }
        }

        if (hasReplacedBinary)
        {
            _ = Task.Run(UpdateManager.CleanupOldFiles);
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) =>
        {
            LogManager.Error("Unhandled WinForms ThreadException in Tray engine", e.Exception, "WinForms");
            TrayApplication.TriggerExitFanReset();
        };

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try
        {
            Application.Run(new TrayApplication());
        }
        finally
        {
            TrayApplication.TriggerExitFanReset();
            ReleaseAppMutex();
        }
    }

    internal static void TryBoostBootPriority()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            if (current.PriorityClass == ProcessPriorityClass.Normal)
            {
                current.PriorityClass = ProcessPriorityClass.AboveNormal;
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Boot priority boost skipped: {ex.Message}", "Startup");
        }
    }

    internal static void RestoreNormalPriority()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            if (current.PriorityClass != ProcessPriorityClass.Normal)
            {
                current.PriorityClass = ProcessPriorityClass.Normal;
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Priority restore skipped: {ex.Message}", "Startup");
        }
    }

    internal static string GetMulticoreJitProfileRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nitrous", "jit");

    internal static bool TryStartMulticoreJit(string profileName, string? rootOverride = null)
    {
        try
        {
            string root = rootOverride ?? GetMulticoreJitProfileRoot();
            Directory.CreateDirectory(root);
            ProfileOptimization.SetProfileRoot(root);
            ProfileOptimization.StartProfile(profileName);
            return true;
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Multicore JIT init skipped ({profileName}): {ex.Message}", "Startup");
            return false;
        }
    }

    internal static double GetElapsedSinceProcessStartMs() =>
        Stopwatch.GetElapsedTime(ProcessStartTimestamp).TotalMilliseconds;

    internal static double? GetElapsedSinceOsProcessStartMs()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return Math.Max(0, (DateTime.Now - current.StartTime).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            if (LogManager.IsDebugEnabled) LogManager.Debug($"Process.StartTime read failed: {ex.Message}", "Startup");
            return null;
        }
    }

    internal static string FormatStartupSummary(string role, double stage1Ms, double stage2Ms, double? totalFromOsStartMs)
    {
        string core = role == "Tray"
            ? $"Tray ready in {stage1Ms:F0} ms; boot applied in {stage2Ms:F0} ms"
            : $"Dashboard ctor in {stage1Ms:F0} ms; first frame in {stage2Ms:F0} ms";

        return totalFromOsStartMs.HasValue
            ? $"{core} (osStart: {totalFromOsStartMs.Value:F0} ms)"
            : core;
    }

    internal static bool WaitForHardwareSupport(
        Func<bool>? probe = null,
        Action<int>? sleep = null,
        Action? onRetry = null,
        int maxAttempts = 5,
        int retryDelayMs = 500)
    {
        var check = probe ?? AcerWmiManager.IsHardwareSupported;
        var wait = sleep ?? Thread.Sleep;
        var reset = onRetry ?? (probe == null ? AcerCapabilitiesProvider.Invalidate : null);
        int attempts = Math.Max(1, maxAttempts);

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            if (check()) return true;
            if (attempt < attempts)
            {
                reset?.Invoke();
                if (retryDelayMs > 0)
                {
                    wait(retryDelayMs);
                }
            }
        }

        return false;
    }

    public static void ReleaseAppMutex()
    {
        try
        {
            mutex?.ReleaseMutex();
        }
        catch { }

        try
        {
            mutex?.Dispose();
        }
        catch { }

        mutex = null;
        _ = 0;
    }

    private static void TerminatePreviousInstances()
    {
        try
        {
            using var cur = Process.GetCurrentProcess();
            var list = Process.GetProcessesByName(cur.ProcessName);
            foreach (var p in list)
            {
                using (p)
                {
                    if (p.Id != cur.Id)
                    {
                        try { p.Kill(); } catch { }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"TerminatePreviousInstances failed: {ex.Message}", "Program");
        }
    }

    public static void SignalExistingDashboard()
    {
        try
        {
            User32.AllowSetForegroundWindow(User32.ASFW_ANY);
        }
        catch (Exception ex)
        {
            LogManager.Debug($"AllowSetForegroundWindow failed: {ex.Message}", "Program");
        }

        try
        {
            if (EventWaitHandle.TryOpenExisting(DashboardEventName, out var showEvent))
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
            LogManager.Debug($"Failed to signal DashboardEvent: {ex.Message}", "Program");
        }

        // If event isn't ready or UI not running, launch or bring existing window to front
        if (!BringExistingDashboardToFront())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath, "--ui")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogManager.Warn($"Failed to launch --ui process: {ex.Message}", "Program");
            }
        }
    }

    public static bool BringExistingDashboardToFront()
    {
        try
        {
            // Fast Win32 lookup by Dashboard window title
            IntPtr hWnd = User32.FindWindow(null, "Nitrous Dashboard");
            if (hWnd != IntPtr.Zero)
            {
                User32.ShowWindow(hWnd, User32.SW_RESTORE);
                User32.SetForegroundWindow(hWnd);
                return true;
            }

            using var cur = Process.GetCurrentProcess();
            var list = Process.GetProcessesByName(cur.ProcessName);
            foreach (var p in list)
            {
                using (p)
                {
                    if (p.Id != cur.Id && p.MainWindowHandle != IntPtr.Zero)
                    {
                        User32.ShowWindow(p.MainWindowHandle, User32.SW_RESTORE);
                        User32.SetForegroundWindow(p.MainWindowHandle);
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"BringExistingDashboardToFront lookup failed: {ex.Message}", "Program");
        }
        return false;
    }

    private static void EnsureTrayRunning()
    {
        bool trayRunning = Mutex.TryOpenExisting(AppMutexName, out var existingTrayMutex);
        existingTrayMutex?.Dispose();
        if (!trayRunning)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogManager.Warn($"EnsureTrayRunning failed to launch background tray: {ex.Message}", "Program");
            }
        }
    }
}
