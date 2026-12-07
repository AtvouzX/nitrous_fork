using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Nitrous.Managers;
using Nitrous.Enums;
using Nitrous.Interop;
using Nitrous.Helpers;

namespace Nitrous.Ui;

public partial class NitrousDashboard : Window
{
    private readonly System.Threading.CancellationTokenSource _windowCts = new();
    private long _lastActivationTick = Environment.TickCount64;
    private Views.GpuTuningPageView? _gpuPage;
    private Views.KeyboardPageView? _keyboardPage;
    private Views.SettingsPageView? _settingsPage;

    private bool _firstFrameRendered;

    internal bool IsFirstFrameRendered => _firstFrameRendered;
    internal bool IsGpuPageCreated => _gpuPage != null;
    internal bool IsKeyboardPageCreated => _keyboardPage != null;
    internal bool IsSettingsPageCreated => _settingsPage != null;

    public Views.GpuTuningPageView GpuPage => EnsureGpuPage();
    public Views.KeyboardPageView KeyboardPage => EnsureKeyboardPage();
    public Views.SettingsPageView SettingsPage => EnsureSettingsPage();

    public System.Windows.Controls.RadioButton BtnPowerEco => DashPage.BtnPowerEco;
    public System.Windows.Controls.RadioButton BtnPowerQuiet => DashPage.BtnPowerQuiet;
    public System.Windows.Controls.RadioButton BtnPowerBal => DashPage.BtnPowerBal;
    public System.Windows.Controls.RadioButton BtnPowerPerf => DashPage.BtnPowerPerf;
    public System.Windows.Controls.RadioButton BtnPowerTurbo => DashPage.BtnPowerTurbo;

    public System.Windows.Controls.RadioButton BtnFanAuto => DashPage.BtnFanAuto;
    public System.Windows.Controls.RadioButton BtnFanMax => DashPage.BtnFanMax;
    public System.Windows.Controls.RadioButton BtnFanCustom => DashPage.BtnFanCustom;

    public System.Windows.Controls.RadioButton BtnRefreshAuto => DashPage.BtnRefreshAuto;
    public System.Windows.Controls.RadioButton BtnRefresh60 => DashPage.BtnRefresh60;
    public System.Windows.Controls.RadioButton BtnRefreshMax => DashPage.BtnRefreshMax;

    public System.Windows.Controls.CheckBox TogDebugging => SettingsPage.TogDebugging;
    public System.Windows.Controls.Button BtnOpenLogsFolder => SettingsPage.BtnOpenLogsFolder;
    public System.Windows.Controls.Button BtnCopyDiagnostics => SettingsPage.BtnCopyDiagnostics;
    public System.Windows.Controls.CheckBox TogAutoApplyClocks => SettingsPage.TogAutoApplyClocks;

    public NitrousDashboard()
    {
        InitializeComponent();

        var dashboardViewModel = new DashboardViewModel();
        DataContext = dashboardViewModel;
        dashboardViewModel.PropertyChanged += OnDashboardViewModelPropertyChanged;

        UpdateChamferGeometry();
        NavDashBtn.Background = NavActiveBgBrush;

        double ctorMs = Program.GetElapsedSinceProcessStartMs();
        LogManager.Info("NitrousDashboard initialized.", "UI");

        if (IsTestHost())
        {
            SystemModelText.Text = "ACER NITRO TEST UNIT";
        }
        else
        {
            void OnFirstContentRendered(object? s, EventArgs e)
            {
                ContentRendered -= OnFirstContentRendered;
                _firstFrameRendered = true;
                Program.RestoreNormalPriority();
                dashboardViewModel.StartDeferredHardwareSync();
                var token = _windowCts.Token;
                System.Threading.Tasks.Task.Run(() =>
                {
                    if (!token.IsCancellationRequested) CheckForPowerModeDrift(marshalToUi: true, token);
                }, token);
                LogManager.Info(
                    Program.FormatStartupSummary(
                        "Dashboard",
                        ctorMs,
                        Program.GetElapsedSinceProcessStartMs(),
                        Program.GetElapsedSinceOsProcessStartMs()),
                    "Startup");
            }
            ContentRendered += OnFirstContentRendered;

            SystemEvents.PowerModeChanged += OnPowerStateChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            System.Threading.Tasks.Task.Run(() =>
            {
                string modelName = SystemInfoManager.GetSystemModel();
                Dispatcher.Invoke(() => SystemModelText.Text = $"{modelName.ToUpperInvariant()}");
            });

            this.Loaded += (s, e) =>
            {
                Dispatcher.InvokeAsync(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(600);
                    Nitrous.Helpers.MemoryHelper.TrimWorkingSet();
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => UpdateChamferGeometry();

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateChamferGeometry();

    public void UpdateChamferGeometry()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        if (w <= 0 || double.IsNaN(w)) w = 375;
        if (h <= 0 || double.IsNaN(h)) h = 660;

        var shellGeom = ChamferGeometryHelper.CreateChamferPathGeometry(w, h, ChamferGeometryHelper.DefaultWindowChamfer);
        WindowRoot.Clip = shellGeom;
        WindowShellFrame.Data = shellGeom;

        if (w > 2 && h > 2)
        {
            var innerGeom = ChamferGeometryHelper.CreateChamferPathGeometry(w - 2, h - 2, ChamferGeometryHelper.DefaultWindowChamfer - 0.4);
            WindowContentGrid.Clip = innerGeom;
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        DisplayManager.InvalidateRefreshRateCache();
        Dispatcher.InvokeAsync(() => DockToTaskbarCorner(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private async void OnPowerStateChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange)
        {
            // Update UI quickly for the Power Pill (AC/Battery state)
            try
            {
                await System.Threading.Tasks.Task.Delay(1500, _windowCts.Token);
                if (!_windowCts.IsCancellationRequested)
                {
                    await Dispatcher.InvokeAsync(RefreshDashboardState);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"Power state dashboard refresh skipped after dispose: {ex.Message}", "UI");
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Power state dashboard refresh failed: {ex.Message}", "UI");
            }
        }
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private static readonly SolidColorBrush ActiveBrush = CreateFrozenBrush("#D94E1F");
    private static readonly SolidColorBrush InactiveBrush = CreateFrozenBrush("#8A8A96");
    private static readonly SolidColorBrush NavActiveBgBrush = CreateFrozenBrush("#121215");
    private static readonly SolidColorBrush NavInactiveBgBrush = CreateFrozenBrush("#00000000");

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => this.Close();

    private Views.GpuTuningPageView EnsureGpuPage()
    {
        if (_gpuPage == null)
        {
            _gpuPage = new Views.GpuTuningPageView { Visibility = GpuPageHost.Visibility };
            GpuPageHost.Content = _gpuPage;
        }
        return _gpuPage;
    }

    private Views.KeyboardPageView EnsureKeyboardPage()
    {
        if (_keyboardPage == null)
        {
            _keyboardPage = new Views.KeyboardPageView { Visibility = KeyboardPageHost.Visibility };
            KeyboardPageHost.Content = _keyboardPage;
        }
        return _keyboardPage;
    }

    private Views.SettingsPageView EnsureSettingsPage()
    {
        if (_settingsPage == null)
        {
            _settingsPage = new Views.SettingsPageView { Visibility = SettingsPageHost.Visibility };
            SettingsPageHost.Content = _settingsPage;
        }
        return _settingsPage;
    }

    private enum DashboardTab
    {
        Dashboard,
        Gpu,
        Keyboard,
        Settings
    }

    private void SelectTab(DashboardTab tab)
    {
        DashPage.Visibility = tab == DashboardTab.Dashboard ? Visibility.Visible : Visibility.Collapsed;
        GpuPageHost.Visibility = tab == DashboardTab.Gpu ? Visibility.Visible : Visibility.Collapsed;
        KeyboardPageHost.Visibility = tab == DashboardTab.Keyboard ? Visibility.Visible : Visibility.Collapsed;
        SettingsPageHost.Visibility = tab == DashboardTab.Settings ? Visibility.Visible : Visibility.Collapsed;

        if (tab == DashboardTab.Gpu)
        {
            EnsureGpuPage().Visibility = Visibility.Visible;
        }
        else if (_gpuPage != null)
        {
            _gpuPage.Visibility = Visibility.Collapsed;
        }

        if (tab == DashboardTab.Keyboard)
        {
            EnsureKeyboardPage().Visibility = Visibility.Visible;
        }
        else if (_keyboardPage != null)
        {
            _keyboardPage.Visibility = Visibility.Collapsed;
        }

        if (tab == DashboardTab.Settings)
        {
            EnsureSettingsPage().Visibility = Visibility.Visible;
            (DataContext as DashboardViewModel)?.EnsureStartupTaskCheckedAsync();
        }
        else if (_settingsPage != null)
        {
            _settingsPage.Visibility = Visibility.Collapsed;
        }

        NavDashIcon.Fill = tab == DashboardTab.Dashboard ? ActiveBrush : InactiveBrush;
        NavDashText.Foreground = tab == DashboardTab.Dashboard ? ActiveBrush : InactiveBrush;
        NavDashBtn.Background = tab == DashboardTab.Dashboard ? NavActiveBgBrush : NavInactiveBgBrush;

        NavGpuIcon.Fill = tab == DashboardTab.Gpu ? ActiveBrush : InactiveBrush;
        NavGpuText.Foreground = tab == DashboardTab.Gpu ? ActiveBrush : InactiveBrush;
        NavGpuBtn.Background = tab == DashboardTab.Gpu ? NavActiveBgBrush : NavInactiveBgBrush;

        NavKeyboardIcon.Fill = tab == DashboardTab.Keyboard ? ActiveBrush : InactiveBrush;
        NavKeyboardText.Foreground = tab == DashboardTab.Keyboard ? ActiveBrush : InactiveBrush;
        NavKeyboardBtn.Background = tab == DashboardTab.Keyboard ? NavActiveBgBrush : NavInactiveBgBrush;

        NavSetIcon.Fill = tab == DashboardTab.Settings ? ActiveBrush : InactiveBrush;
        NavSetText.Foreground = tab == DashboardTab.Settings ? ActiveBrush : InactiveBrush;
        NavSetBtn.Background = tab == DashboardTab.Settings ? NavActiveBgBrush : NavInactiveBgBrush;
    }

    private void NavDashBtn_Click(object sender, RoutedEventArgs e) => SelectTab(DashboardTab.Dashboard);
    private void NavGpuBtn_Click(object sender, RoutedEventArgs e) => SelectTab(DashboardTab.Gpu);
    private void NavKeyboardBtn_Click(object sender, RoutedEventArgs e) => SelectTab(DashboardTab.Keyboard);
    private void NavSetBtn_Click(object sender, RoutedEventArgs e) => SelectTab(DashboardTab.Settings);


    internal void NavigateToDashboard() => NavDashBtn_Click(this, new RoutedEventArgs());
    internal void NavigateToGpu() => NavGpuBtn_Click(this, new RoutedEventArgs());
    internal void NavigateToKeyboard() => NavKeyboardBtn_Click(this, new RoutedEventArgs());
    internal void NavigateToSettings() => NavSetBtn_Click(this, new RoutedEventArgs());

    private static bool IsTestHost()
    {
        string procName = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        return procName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
               procName.Contains("vstest", StringComparison.OrdinalIgnoreCase);
    }

    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (this.Visibility == Visibility.Visible)
        {
            if (IsTestHost())
            {
                CheckForPowerModeDrift();
            }
            else if (_firstFrameRendered)
            {
                var token = _windowCts.Token;
                System.Threading.Tasks.Task.Run(() =>
                {
                    if (!token.IsCancellationRequested) CheckForPowerModeDrift(marshalToUi: true, token);
                }, token);
            }
            RefreshDashboardState();
        }
    }

    private void CheckForPowerModeDrift(bool marshalToUi = false, System.Threading.CancellationToken token = default)
    {
        try
        {
            var detected = AcerWmiManager.GetActivePowerMode();
            var saved = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

            if (HardwareSafetyPolicy.HasDrift(detected, saved))
            {
                var resolved = HardwareSafetyPolicy.ResolveDrift(detected, saved);
                LogManager.Info($"Hardware power mode drift detected on window activation: {saved} -> {resolved}", "UI");
                bool isOnline = AcerWmiManager.GetPowerState().OnAc;
                SettingsManager.Save("LastPowerMode", (int)resolved);
                SettingsManager.Save(isOnline ? "LastAcPowerMode" : "LastDcPowerMode", (int)resolved);

                void ApplyToVm()
                {
                    if (!token.IsCancellationRequested && DataContext is DashboardViewModel vm)
                    {
                        vm.ActivePowerProfile = resolved;
                    }
                }

                if (marshalToUi)
                {
                    Dispatcher.InvokeAsync(ApplyToVm);
                }
                else
                {
                    ApplyToVm();
                }
            }
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Drift check on window activation failed: {ex.Message}", "UI");
        }
    }

    public void RefreshDashboardState()
    {
        var activeMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var activeFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile f)
            ? f
            : FanProfile.Auto;
        var activeRefresh = (RefreshProfile)SettingsManager.Get("RefreshMode", (int)RefreshProfile.Auto);

        BtnPowerBal.IsChecked = activeMode == PowerProfile.Balanced;
        BtnPowerPerf.IsChecked = activeMode == PowerProfile.Performance;
        BtnPowerTurbo.IsChecked = activeMode == PowerProfile.Turbo;

        BtnFanAuto.IsChecked = activeFan == FanProfile.Auto;
        BtnFanMax.IsChecked = activeFan == FanProfile.Max;
        BtnFanCustom.IsChecked = activeFan == FanProfile.Medium;

        BtnRefreshAuto.IsChecked = activeRefresh == RefreshProfile.Auto;
        BtnRefresh60.IsChecked = activeRefresh == RefreshProfile.Hz60;
        BtnRefreshMax.IsChecked = activeRefresh == RefreshProfile.MaxHz;

        if (DataContext is DashboardViewModel vm)
        {
            vm.ActivePowerProfile = activeMode;
            // Quiet is hidden while Eco holds its battery slot, so availability must be
            // fresh before the rail decides which of the two reads as selected.
            vm.RefreshPowerModeAvailability();
            BtnPowerEco.IsChecked = vm.IsEcoSelected;
            BtnPowerQuiet.IsChecked = vm.IsQuietSelected;

            vm.SyncActiveFanMode(activeFan);
            vm.ActiveRefreshProfile = activeRefresh;
            vm.UpdateBatteryBadge();
            vm.RefreshWhisperState();
        }
        else
        {
            BtnPowerEco.IsChecked = activeMode == PowerProfile.Eco;
            BtnPowerQuiet.IsChecked = activeMode == PowerProfile.Quiet;
        }

        // Refresh Hotkey labels in keyboard view only if already created
        _keyboardPage?.RefreshHotkeys();
        _keyboardPage?.InitializeKeyboardLighting();
        _keyboardPage?.RefreshBacklightUi();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _lastActivationTick = Environment.TickCount64;
        this.Topmost = SettingsManager.Get("IsPinned", false);

        DockToTaskbarCorner();
    }

    /// <summary>
    /// Docks bottom-right above the taskbar on the monitor nearest the cursor,
    /// following taskbar moves and monitor changes. Test hook bypasses Screen lookup.
    /// </summary>
    internal void DockToTaskbarCorner(
        System.Drawing.Rectangle? workAreaOverride = null,
        System.Drawing.Point? cursorOverride = null)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0) return;

        var cursor = cursorOverride ?? System.Windows.Forms.Cursor.Position;
        var area = workAreaOverride ?? NearestWorkingArea(screens, cursor);

        // WinForms pixels -> WPF device-independent units.
        var source = PresentationSource.FromVisual(this);
        double scaleX = 1.0, scaleY = 1.0;
        if (source?.CompositionTarget != null)
        {
            scaleX = source.CompositionTarget.TransformFromDevice.M11;
            scaleY = source.CompositionTarget.TransformFromDevice.M22;
        }

        double dashW = double.IsNaN(Width) || Width <= 0 ? 375 : Width;
        double dashH = double.IsNaN(Height) || Height <= 0 ? 580 : Height;
        var (left, top) = Helpers.WindowPlacementHelper.ComputeDashboardDock(
            area.Left * scaleX, area.Top * scaleY, area.Right * scaleX, area.Bottom * scaleY,
            dashW, dashH);

        this.Left = left;
        this.Top = top;
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (this.Topmost || IsCompanionDialogOpen) return;

        // Grace period: ignore transient deactivation during process startup or companion IFEO execution
        if (Environment.TickCount64 - _lastActivationTick < 1500) return;

        this.WindowState = WindowState.Minimized;
        Nitrous.Helpers.MemoryHelper.TrimWorkingSet();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        HandleWindowStateChanged(this.WindowState);
    }

    /// <summary>Test seam: state reaction without needing a shown HWND.</summary>
    internal void HandleWindowStateChanged(WindowState state)
    {
        if (state == WindowState.Minimized)
        {
            (DataContext as DashboardViewModel)?.PausePolling();
            Nitrous.Helpers.MemoryHelper.TrimWorkingSet();
        }
        else if (state == WindowState.Normal)
        {
            (DataContext as DashboardViewModel)?.ResumePolling();
        }
    }

    public void RestoreAndActivate()
    {
        LogManager.Info("Dashboard RestoreAndActivate requested.", "UI");
        _lastActivationTick = Environment.TickCount64;

        if (this.WindowState == WindowState.Minimized)
        {
            this.WindowState = WindowState.Normal;
        }

        DockToTaskbarCorner();
        this.Show();
        this.Activate();
        this.Focus();

        var helper = new System.Windows.Interop.WindowInteropHelper(this);
        if (helper.Handle != IntPtr.Zero)
        {
            User32.ShowWindow(helper.Handle, User32.SW_RESTORE);
            User32.SetForegroundWindow(helper.Handle);
        }

        ActivateOpenCompanionWindows();

        CheckForPowerModeDrift();
        RefreshDashboardState();
    }

    /// <summary>
    /// Keeps the power, fan, and refresh rails in step with the view model.
    /// </summary>
    private void OnDashboardViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (DataContext is not DashboardViewModel vm) return;

        switch (e.PropertyName)
        {
            case nameof(DashboardViewModel.IsAutoFanMode):
                BtnFanAuto.IsChecked = vm.IsAutoFanMode;
                BtnFanMax.IsChecked = vm.IsMaxFanMode;
                BtnFanCustom.IsChecked = vm.IsCustomFanMode;
                break;
            case nameof(DashboardViewModel.ActivePowerProfile):
            case nameof(DashboardViewModel.IsEcoSelected):
            case nameof(DashboardViewModel.IsQuietSelected):
                BtnPowerEco.IsChecked = vm.IsEcoSelected;
                BtnPowerQuiet.IsChecked = vm.IsQuietSelected;
                BtnPowerBal.IsChecked = vm.ActivePowerProfile == PowerProfile.Balanced;
                BtnPowerPerf.IsChecked = vm.ActivePowerProfile == PowerProfile.Performance;
                BtnPowerTurbo.IsChecked = vm.ActivePowerProfile == PowerProfile.Turbo;
                break;
            case nameof(DashboardViewModel.ActiveRefreshProfile):
                BtnRefreshAuto.IsChecked = vm.ActiveRefreshProfile == RefreshProfile.Auto;
                BtnRefresh60.IsChecked = vm.ActiveRefreshProfile == RefreshProfile.Hz60;
                BtnRefreshMax.IsChecked = vm.ActiveRefreshProfile == RefreshProfile.MaxHz;
                break;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Program.RestoreNormalPriority();
        LogManager.Info("Dashboard window closed; disposing resources.", "UI");
        SystemEvents.PowerModeChanged -= OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _windowCts.Cancel();
        _windowCts.Dispose();
        SettingsManager.Save("IsPinned", this.Topmost);
        if (DataContext is DashboardViewModel viewModel) viewModel.PropertyChanged -= OnDashboardViewModelPropertyChanged;
        (DataContext as IDisposable)?.Dispose();
    }
}



