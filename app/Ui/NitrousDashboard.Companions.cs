using System;
using System.Windows;

namespace Nitrous.Ui;

public partial class NitrousDashboard
{
    private ScenariosWindow? _activeScenarioWindow;
    private FanCurveWindow? _activeCurveWindow;
    private AcerServicesWindow? _activeServicesWindow;

    internal bool IsCompanionDialogOpen =>
        (_activeScenarioWindow != null) || (_activeCurveWindow != null) || (_activeServicesWindow != null);

    internal bool IsServicesWindowOpen => _activeServicesWindow != null;

    internal void CloseAcerServicesManagerForTesting() => _activeServicesWindow?.Close();

    private void ActivateOpenCompanionWindows()
    {
        if (_activeCurveWindow != null && _activeCurveWindow.IsLoaded)
        {
            _activeCurveWindow.Activate();
        }
        if (_activeScenarioWindow != null && _activeScenarioWindow.IsLoaded)
        {
            _activeScenarioWindow.Activate();
        }
        if (_activeServicesWindow != null && _activeServicesWindow.IsLoaded)
        {
            _activeServicesWindow.Activate();
        }
    }

    private static System.Drawing.Rectangle NearestWorkingArea(
        System.Windows.Forms.Screen[] screens, System.Drawing.Point cursor)
    {
        if (screens.Length == 0) return System.Drawing.Rectangle.Empty;

        var areas = new (double Left, double Top, double Right, double Bottom)[screens.Length];
        for (int i = 0; i < screens.Length; i++)
        {
            var wa = screens[i].WorkingArea;
            areas[i] = (wa.Left, wa.Top, wa.Right, wa.Bottom);
        }

        int idx = Helpers.WindowPlacementHelper.FindNearestWorkingAreaIndex(areas, cursor.X, cursor.Y);
        return idx >= 0 ? screens[idx].WorkingArea : screens[0].WorkingArea;
    }

    internal void OpenScenarioManager()
    {
        if (_activeScenarioWindow != null && _activeScenarioWindow.IsLoaded)
        {
            _activeScenarioWindow.Activate();
            return;
        }

        _activeScenarioWindow = new ScenariosWindow((DashboardViewModel)DataContext)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        PositionCompanionWindow(_activeScenarioWindow);
        _activeScenarioWindow.Closed += (_, _) => _activeScenarioWindow = null;
        try
        {
            _activeScenarioWindow.Show();
        }
        catch
        {
            _activeScenarioWindow = null;
            throw;
        }
    }

    /// <summary>
    /// Docks a companion window to the left of the dashboard using the same
    /// placement as the Fan Curve editor, clamped inside the nearest monitor.
    /// </summary>
    internal void PositionCompanionWindow(Window companion)
    {
        companion.WindowStartupLocation = WindowStartupLocation.Manual;

        double currentLeft = double.IsNaN(this.Left)
            ? (SystemParameters.WorkArea.Width / 2) - (this.Width / 2)
            : this.Left;
        double currentTop = double.IsNaN(this.Top)
            ? (SystemParameters.WorkArea.Height / 2) - (this.Height / 2)
            : this.Top;

        // Clamp to the monitor nearest the dashboard (not just primary).
        // Screens report device pixels; dashboard Left/Top are DIPs — convert first.
        var source = PresentationSource.FromVisual(this);
        var toDevice = source?.CompositionTarget?.TransformToDevice;
        var centerDip = new System.Windows.Point(currentLeft + this.Width / 2, currentTop + this.Height / 2);
        var centerDev = toDevice.HasValue ? toDevice.Value.Transform(centerDip) : centerDip;
        var cursorDev = new System.Drawing.Point((int)centerDev.X, (int)centerDev.Y);
        var area = NearestWorkingArea(System.Windows.Forms.Screen.AllScreens, cursorDev);
        double scaleX = 1.0, scaleY = 1.0;
        if (source?.CompositionTarget != null)
        {
            scaleX = source.CompositionTarget.TransformFromDevice.M11;
            scaleY = source.CompositionTarget.TransformFromDevice.M22;
        }
        var (targetLeft, targetTop) = Helpers.WindowPlacementHelper.ComputeCurveEditorPosition(
            currentLeft, currentTop, this.Width, this.Height,
            companion.Width, companion.Height,
            area.Left * scaleX, area.Top * scaleY, area.Right * scaleX, area.Bottom * scaleY);

        companion.Left = targetLeft;
        companion.Top = targetTop;
    }

    internal void OpenCurveEditor()
    {
        if (_activeCurveWindow != null && _activeCurveWindow.IsLoaded)
        {
            _activeCurveWindow.Activate();
            return;
        }

        _activeCurveWindow = new FanCurveWindow((DashboardViewModel)DataContext)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        PositionCompanionWindow(_activeCurveWindow);
        _activeCurveWindow.Closed += (_, _) => _activeCurveWindow = null;
        try
        {
            _activeCurveWindow.Show();
        }
        catch
        {
            _activeCurveWindow = null;
            throw;
        }
    }

    internal void OpenAcerServicesManager()
    {
        if (_activeServicesWindow != null && _activeServicesWindow.IsLoaded)
        {
            _activeServicesWindow.Activate();
            return;
        }

        var vm = (DashboardViewModel)DataContext;
        _activeServicesWindow = new AcerServicesWindow(vm)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        PositionCompanionWindow(_activeServicesWindow);
        _activeServicesWindow.Closed += (_, _) => _activeServicesWindow = null;
        _ = vm.RefreshAcerServicesAsync();
        try
        {
            _activeServicesWindow.Show();
        }
        catch
        {
            _activeServicesWindow = null;
            throw;
        }
    }
}
