using System;
using System.Windows;
using System.Windows.Input;
using Nitrous.Helpers;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace Nitrous.Ui;

/// <summary>
/// Docked companion window listing detected Acer OEM services with impact details and per-service or preset controls.
/// </summary>
public partial class AcerServicesWindow : Window
{
    private readonly DashboardViewModel _viewModel;

    public AcerServicesWindow(DashboardViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        UpdateChamferGeometry();
        Loaded += (_, _) => UpdateChamferGeometry();
        SizeChanged += (_, _) => UpdateChamferGeometry();
    }

    public void UpdateChamferGeometry()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        if (w <= 0 || double.IsNaN(w)) w = 880;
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

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.IsStopAllConfirmVisible = false;
        base.OnClosed(e);
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
