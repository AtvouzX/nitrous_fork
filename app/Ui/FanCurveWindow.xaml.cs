using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Enums;
using System.ComponentModel;

using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using Panel = System.Windows.Controls.Panel;

namespace Nitrous.Ui;

public partial class FanCurveWindow : Window
{
    private readonly DashboardViewModel _viewModel;
    private List<Point> _cpuPoints = new();
    private List<Point> _gpuPoints = new();
    private PowerProfile _editingProfile;
    private string _editingPreset = "Auto";
    private List<string> _presets = new();
    private List<Point> ActivePoints => TabCpu.IsChecked == true ? _cpuPoints : _gpuPoints;

    private readonly List<UIElement> _pointHandles = new();
    private readonly Dictionary<string, (List<Point> Cpu, List<Point> Gpu)> _draftCurves = new();
    private int _draggingIndex = -1;
    private bool _isLoadingUi;
    private bool _isSaving;
    private string CurrentCurveKey => _editingPreset == "Auto" ? _editingProfile.ToString() : _editingPreset;

    private const double MinTemp = 30.0;
    private const double MaxTemp = 100.0;
    private const double MinSpeed = 0.0;
    private const double MaxSpeed = 100.0;

    public FanCurveWindow(DashboardViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        // Listen for Power Profile changes from the Dashboard
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;

        _editingProfile = _viewModel.ActivePowerProfile;
        if (_editingProfile == PowerProfile.Quiet) ProfileQuiet.IsChecked = true;
        else if (_editingProfile == PowerProfile.Performance || _editingProfile == PowerProfile.Turbo) ProfilePerformance.IsChecked = true;
        else ProfileBalanced.IsChecked = true;

        _editingPreset = SettingsManager.Get("ActiveFanCurvePreset", "Auto");
        LoadPresets();
        SyncRampSelection();

        if (_editingPreset != "Auto")
        {
            TogUseCustomPreset.IsChecked = true;
            ProfileSelectorContainer.IsEnabled = false;
            LoadCurvesForPreset(_editingPreset);
        }
        else
        {
            PresetViewPanel.IsEnabled = false;
            LoadCurvesForProfile(_editingProfile);
        }

        UpdateWarningText();

        this.Loaded += (s, e) =>
        {
            UpdateChamferGeometry();
            RedrawGraph();
        };
        this.SizeChanged += (s, e) => UpdateChamferGeometry();
        GraphCanvas.SizeChanged += (s, e) => RedrawGraph();
        GraphCanvas.LostMouseCapture += (_, _) =>
        {
            _draggingIndex = -1;
            NodeTooltip.Visibility = Visibility.Hidden;
        };
        UpdateChamferGeometry();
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

    private void LoadPresets()
    {
        string saved = SettingsManager.Get("FanCurvePresets", "Custom 1");
        _presets = new List<string> { "Quiet", "Balanced", "Performance", "Turbo" };
        _presets.AddRange(saved.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(p => !_presets.Contains(p)));
        
        PresetCombo.SelectionChanged -= PresetCombo_SelectionChanged;
        PresetCombo.ItemsSource = null;
        PresetCombo.ItemsSource = _presets;
        if (!_presets.Contains(_editingPreset)) _editingPreset = "Auto";
        PresetCombo.SelectedItem = _editingPreset;
        PresetCombo.SelectionChanged += PresetCombo_SelectionChanged;
    }

    private void SavePresets()
    {
        var customOnly = _presets.Where(p => p != "Quiet" && p != "Balanced" && p != "Performance" && p != "Turbo");
        SettingsManager.Save("FanCurvePresets", string.Join(",", customOnly));
    }

    private void SyncRampSelection()
    {
        var current = _viewModel.FanRampDown;
        RampOff.IsChecked = current == FanRamp.Off;
        RampGentle.IsChecked = current == FanRamp.Gentle;
        RampBalanced.IsChecked = current == FanRamp.Balanced;
        RampFast.IsChecked = current == FanRamp.Fast;
    }

    private void Ramp_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton { Tag: string value })
            _viewModel.FanRampDown = value;
    }
    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // If the user clicks a power profile on the Dashboard, update the warning text
        if (e.PropertyName == nameof(DashboardViewModel.ActivePowerProfile))
        {
            if (_editingPreset == "Auto")
            {
                _editingProfile = _viewModel.ActivePowerProfile;
                
                ProfileQuiet.Checked -= Profile_Checked;
                ProfileBalanced.Checked -= Profile_Checked;
                ProfilePerformance.Checked -= Profile_Checked;
                
                if (_editingProfile == PowerProfile.Quiet) ProfileQuiet.IsChecked = true;
                else if (_editingProfile == PowerProfile.Performance || _editingProfile == PowerProfile.Turbo) ProfilePerformance.IsChecked = true;
                else ProfileBalanced.IsChecked = true;

                ProfileQuiet.Checked += Profile_Checked;
                ProfileBalanced.Checked += Profile_Checked;
                ProfilePerformance.Checked += Profile_Checked;

                LoadCurvesForProfile(_editingProfile);
            }
            UpdateWarningText();
        }
        // If the user switches Fan Mode away from Custom, close the editor automatically
        else if (e.PropertyName == nameof(DashboardViewModel.IsCustomFanEnabled))
        {
            if (!_viewModel.IsCustomFanEnabled)
            {
                this.Close();
            }
        }
    }

    private void UpdateWarningText()
    {
        if (WarningTempTextBlock == null || WarningBanner == null) return;

        string activeProfile = _viewModel.ActivePowerProfile.ToString();
        string preset = _editingPreset == "Auto" ? activeProfile : _editingPreset;

        if (preset == "Quiet" && (activeProfile == "Performance" || activeProfile == "Turbo"))
        {
            WarningTempTextBlock.Text = $"Warning: Using a Quiet curve on {activeProfile} mode may cause overheating.";
            WarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            WarningBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void StashCurrentDraft()
    {
        _draftCurves[CurrentCurveKey] = (new List<Point>(_cpuPoints), new List<Point>(_gpuPoints));
    }

    private void LoadCurvesFromDraftOrRegistry(string key, PowerProfile defaultProfile)
    {
        if (_draftCurves.TryGetValue(key, out var draft))
        {
            _cpuPoints = new List<Point>(draft.Cpu);
            _gpuPoints = new List<Point>(draft.Gpu);
        }
        else
        {
            _cpuPoints = FanCurveHelper.LoadCurveFromRegistry($"CpuCurve_{key}", FanCurveHelper.GetDefaultCpuCurve(defaultProfile));
            _gpuPoints = FanCurveHelper.LoadCurveFromRegistry($"GpuCurve_{key}", FanCurveHelper.GetDefaultGpuCurve(defaultProfile));
        }
        if (this.IsLoaded) RedrawGraph();
    }

    private void LoadCurvesForPreset(string preset) =>
        LoadCurvesFromDraftOrRegistry(preset, PowerProfile.Balanced);

    private void LoadCurvesForProfile(PowerProfile profile) =>
        LoadCurvesFromDraftOrRegistry(profile.ToString(), profile);

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        _draggingIndex = -1;
        if (NodeTooltip != null) NodeTooltip.Visibility = Visibility.Hidden;
        if (GraphCanvas != null) RedrawGraph();
    }

    private void Profile_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !this.IsLoaded || TogUseCustomPreset.IsChecked == true) return;

        StashCurrentDraft();

        if (ProfileQuiet.IsChecked == true) _editingProfile = PowerProfile.Quiet;
        else if (ProfilePerformance.IsChecked == true) _editingProfile = PowerProfile.Performance;
        else _editingProfile = PowerProfile.Balanced;

        LoadCurvesForProfile(_editingProfile);
    }

    private void TogUseCustomPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !this.IsLoaded) return;
        ProfileSelectorContainer.IsEnabled = false;
        PresetViewPanel.IsEnabled = true;

        StashCurrentDraft();

        _editingPreset = PresetCombo.SelectedItem?.ToString() ?? "Custom 1";
        if (!_presets.Contains(_editingPreset))
        {
            _presets.Add(_editingPreset);
            SavePresets();
            LoadPresets();
        }
        LoadCurvesForPreset(_editingPreset);
        UpdateWarningText();
    }

    private void TogUseCustomPreset_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !this.IsLoaded) return;
        ProfileSelectorContainer.IsEnabled = true;
        PresetViewPanel.IsEnabled = false;

        if (_editingPreset != "Auto")
        {
            StashCurrentDraft();
        }

        _editingPreset = "Auto";
        LoadCurvesForProfile(_editingProfile);
        UpdateWarningText();
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || !this.IsLoaded || PresetCombo.SelectedItem == null || TogUseCustomPreset.IsChecked == false) return;

        if (_editingPreset != "Auto")
        {
            StashCurrentDraft();
        }

        _editingPreset = PresetCombo.SelectedItem.ToString() ?? "Custom 1";
        LoadCurvesForPreset(_editingPreset);
        UpdateWarningText();
    }

    private void AddPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_presets.Count >= 14) // 4 built-in defaults + 10 custom presets
        {
            System.Windows.MessageBox.Show("Maximum limit of 10 custom presets reached.", "Nitrous", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int count = 1;
        string newName = $"Custom {count}";
        while (_presets.Contains(newName))
        {
            count++;
            newName = $"Custom {count}";
        }
        
        _presets.Add(newName);
        SavePresets();
        LoadPresets();
        PresetCombo.SelectedItem = newName;
    }

    private static bool IsBuiltInPreset(string name) =>
        name is "Auto" or "Quiet" or "Balanced" or "Performance" or "Turbo";

    private void DelPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (IsBuiltInPreset(_editingPreset))
        {
            System.Windows.MessageBox.Show("Cannot delete a built-in default preset.", "Nitrous", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_presets.Count <= 5) // 4 defaults + 1 custom
        {
            System.Windows.MessageBox.Show("You must have at least one custom preset.", "Nitrous", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string deletedPreset = _editingPreset;
        _draftCurves.Remove(deletedPreset);
        SettingsManager.Delete($"CpuCurve_{deletedPreset}");
        SettingsManager.Delete($"GpuCurve_{deletedPreset}");
        if (SettingsManager.GetString("ActiveFanCurvePreset", "Auto") == deletedPreset)
        {
            SettingsManager.Save("ActiveFanCurvePreset", "Auto");
            SettingsManager.Save("FanCurveVersion", DateTime.UtcNow.Ticks);
        }

        _presets.Remove(deletedPreset);
        SavePresets();
        LoadPresets();

        _isLoadingUi = true;
        try
        {
            TogUseCustomPreset.IsChecked = false;
            ProfileSelectorContainer.IsEnabled = true;
            PresetViewPanel.IsEnabled = false;
        }
        finally { _isLoadingUi = false; }

        LoadCurvesForProfile(_editingProfile);
        UpdateWarningText();
    }

    private void RenPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (IsBuiltInPreset(_editingPreset))
        {
            System.Windows.MessageBox.Show("Cannot rename a built-in default preset.", "Nitrous", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        PresetViewPanel.Visibility = Visibility.Collapsed;
        PresetRenamePanel.Visibility = Visibility.Visible;
        RenameTextBox.Text = _editingPreset;
        RenameTextBox.Focus();
        RenameTextBox.SelectAll();
    }

    private void CancelRename()
    {
        PresetRenamePanel.Visibility = Visibility.Collapsed;
        PresetViewPanel.Visibility = Visibility.Visible;
    }

    private void CancelRenameBtn_Click(object sender, RoutedEventArgs e) => CancelRename();
    private void ConfirmRenameBtn_Click(object sender, RoutedEventArgs e) => CommitRename();

    private void RenameTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitRename();
        else if (e.Key == Key.Escape) CancelRename();
    }

    private void CommitRename()
    {
        string newName = RenameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(newName) || newName == _editingPreset)
        {
            CancelRename();
            return;
        }

        if (_presets.Contains(newName, StringComparer.OrdinalIgnoreCase) || newName == "Auto")
        {
            System.Windows.MessageBox.Show("A preset with this name already exists.", "Nitrous", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string oldPreset = _editingPreset;
        _draftCurves.Remove(oldPreset);
        _draftCurves[newName] = (new List<Point>(_cpuPoints), new List<Point>(_gpuPoints));

        // Save current points to the new name in registry immediately
        FanCurveHelper.SaveCurveToRegistry($"CpuCurve_{newName}", _cpuPoints);
        FanCurveHelper.SaveCurveToRegistry($"GpuCurve_{newName}", _gpuPoints);

        // Delete old keys from registry to prevent zombie curves
        SettingsManager.Delete($"CpuCurve_{oldPreset}");
        SettingsManager.Delete($"GpuCurve_{oldPreset}");
        if (SettingsManager.GetString("ActiveFanCurvePreset", "Auto") == oldPreset)
        {
            SettingsManager.Save("ActiveFanCurvePreset", newName);
            SettingsManager.Save("FanCurveVersion", DateTime.UtcNow.Ticks);
        }

        // Update list
        int index = _presets.IndexOf(oldPreset);
        if (index >= 0)
        {
            _presets[index] = newName;
        }
        else
        {
            _presets.Add(newName);
        }

        _editingPreset = newName;
        
        SavePresets();
        LoadPresets();

        PresetCombo.SelectedItem = _editingPreset;

        PresetRenamePanel.Visibility = Visibility.Collapsed;
        PresetViewPanel.Visibility = Visibility.Visible;
    }

    private void ResetBtn_Click(object sender, RoutedEventArgs e)
    {
        PowerProfile defaultProfile = _editingPreset == "Auto" ? _editingProfile : PowerProfile.Balanced;

        if (TabCpu.IsChecked == true)
            _cpuPoints = new List<Point>(FanCurveHelper.GetDefaultCpuCurve(defaultProfile));
        else
            _gpuPoints = new List<Point>(FanCurveHelper.GetDefaultGpuCurve(defaultProfile));

        RedrawGraph();
    }

    private async void SaveBtn_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    internal async System.Threading.Tasks.Task SaveAsync()
    {
        if (_isSaving) return;
        _isSaving = true;
        try
        {
            bool fanWritable = AcerWmiManager.IsFanControlAllowed();
            bool applyToFans = _viewModel.IsCurveModeEnabled && fanWritable;
            if (applyToFans)
            {
                _viewModel.SyncActiveFanMode(FanProfile.Medium);
            }

            // Flush all dirty draft curves plus active view to registry
            StashCurrentDraft();
            foreach (var (key, pair) in _draftCurves)
            {
                FanCurveHelper.SaveCurveToRegistry($"CpuCurve_{key}", pair.Cpu);
                FanCurveHelper.SaveCurveToRegistry($"GpuCurve_{key}", pair.Gpu);
            }
            _draftCurves.Clear();

            // Persist settings and bump version so background engine immediately reloads
            SettingsManager.Save("ActiveFanCurvePreset", _editingPreset);
            SettingsManager.Save("IsCurveModeEnabled", _viewModel.IsCurveModeEnabled ? 1 : 0);
            if (applyToFans)
            {
                bool isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                                System.Windows.Forms.PowerLineStatus.Online;
                AcerWmiManager.SaveTrackedFanMode(FanProfile.Medium, isOnline);
            }
            SettingsManager.Save("FanCurveVersion", DateTime.UtcNow.Ticks);

            // Immediately evaluate current telemetry and apply fans only when curve mode is active & writable
            if (applyToFans)
            {
                try
                {
                    var telemetry = AcerWmiManager.GetSystemTelemetry();
                    int currentCpuTemp = telemetry.CpuTemp > 0 ? telemetry.CpuTemp : 50;
                    int currentGpuTemp = telemetry.GpuTemp > 0 ? telemetry.GpuTemp : currentCpuTemp;

                    int cpuSpd = FanCurveHelper.GetClampedSpeed(_cpuPoints, currentCpuTemp);
                    int gpuSpd = FanCurveHelper.GetClampedSpeed(_gpuPoints, currentGpuTemp);

                    await AcerWmiManager.SetFansAsync(FanProfile.Medium, cpuSpd, gpuSpd);
                }
                catch (Exception ex)
                {
                    LogManager.Warn($"Failed to immediately apply fan curve: {ex.Message}", "FanCurve");
                }
            }

            Close();
        }
        finally
        {
            _isSaving = false;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    private void RedrawGraph()
    {
        // Prevent execution if window is rendering early or lists aren't loaded yet
        if (GraphCanvas.ActualWidth == 0 || GraphCanvas.ActualHeight == 0) return;
        if (_cpuPoints == null || _gpuPoints == null) return;

        // Sort lists in place to prevent horizontal dragging glitches
        if (TabCpu.IsChecked == true)
            _cpuPoints = _cpuPoints.OrderBy(p => p.X).ToList();
        else
            _gpuPoints = _gpuPoints.OrderBy(p => p.X).ToList();

        foreach (var handle in _pointHandles) GraphCanvas.Children.Remove(handle);
        _pointHandles.Clear();

        var points = ActivePoints;
        var pointCollection = new PointCollection();

        // 1. Extend flat line to the left edge if the first point > 30C
        double firstPx = TempToX(points.First().X);
        double firstPy = SpeedToY(points.First().Y);
        if (firstPx > 0)
        {
            pointCollection.Add(new Point(0, firstPy));
        }

        // 2. Draw actual curve points & styled SVG handles
        for (int i = 0; i < points.Count; i++)
        {
            double px = TempToX(points[i].X);
            double py = SpeedToY(points[i].Y);
            var canvasPt = new Point(px, py);

            pointCollection.Add(canvasPt);

            // Create the outer stroke ring (Ignite Ember tokens)
            var outerRing = new Ellipse
            {
                Width = 18,
                Height = 18,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#121215")),
                Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D94E1F")),
                StrokeThickness = 2.5,
                Cursor = Cursors.Hand,
                Tag = i
            };

            // Create the inner solid dot
            var innerDot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E85D2A")),
                IsHitTestVisible = false // Let the outer ring handle clicks
            };

            Canvas.SetLeft(outerRing, px - 9);
            Canvas.SetTop(outerRing, py - 9);

            Canvas.SetLeft(innerDot, px - 3);
            Canvas.SetTop(innerDot, py - 3);

            outerRing.MouseLeftButtonDown += Handle_MouseDown;

            _pointHandles.Add(outerRing);
            _pointHandles.Add(innerDot);

            GraphCanvas.Children.Add(outerRing);
            GraphCanvas.Children.Add(innerDot);
        }

        // 3. Extend flat line to the right edge if last point < 100C
        double lastPx = TempToX(points.Last().X);
        double lastPy = SpeedToY(points.Last().Y);
        if (lastPx < GraphCanvas.ActualWidth)
        {
            pointCollection.Add(new Point(GraphCanvas.ActualWidth, lastPy));
        }

        CurveLine.Points = pointCollection;

        // Ensure tooltip stays on top of drawn lines and nodes
        Panel.SetZIndex(NodeTooltip, 999);
    }

    private void Handle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Ellipse handle && handle.Tag is int index)
        {
            _draggingIndex = index;
            NodeTooltip.Visibility = Visibility.Visible;
            Mouse.Capture(GraphCanvas);
            UpdateTooltipPosition();
            e.Handled = true;
        }
    }

    private void GraphCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingIndex == -1) return;

        var pos = e.GetPosition(GraphCanvas);
        double newTemp = XToTemp(pos.X);
        double newSpeed = YToSpeed(pos.Y);

        newSpeed = FanCurveGraphHelper.ConstrainSpeed(newSpeed, MinSpeed, MaxSpeed);

        // 1. Apply Snap to Grid logic (Rounds to nearest 5)
        if (TogSnapToGrid.IsChecked == true)
        {
            newTemp = FanCurveGraphHelper.SnapToGrid(newTemp, 5.0);
            newSpeed = FanCurveGraphHelper.SnapToGrid(newSpeed, 5.0);
        }

        // 2. Constrain X (Temperature) dynamically based on neighbors
        // Ensure nodes can never overlap. If snapping is on, enforce a 5-degree gap, otherwise 2-degree.
        double minGap = TogSnapToGrid.IsChecked == true ? 5.0 : 2.0;
        double? prevTemp = _draggingIndex > 0 ? ActivePoints[_draggingIndex - 1].X : null;
        double? nextTemp = _draggingIndex < ActivePoints.Count - 1 ? ActivePoints[_draggingIndex + 1].X : null;

        newTemp = FanCurveGraphHelper.ConstrainTemperature(newTemp, prevTemp, nextTemp, MinTemp, MaxTemp, minGap);

        ActivePoints[_draggingIndex] = new Point(newTemp, newSpeed);

        RedrawGraph();
        UpdateTooltipPosition();
    }

    private void GraphCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _draggingIndex = -1;
        NodeTooltip.Visibility = Visibility.Hidden;
        Mouse.Capture(null);
    }

    private void GraphCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        if (Mouse.Captured != GraphCanvas)
        {
            _draggingIndex = -1;
            NodeTooltip.Visibility = Visibility.Hidden;
        }
    }

    private void UpdateTooltipPosition()
    {
        if (_draggingIndex == -1) return;

        var pt = ActivePoints[_draggingIndex];
        double px = TempToX(pt.X);
        double py = SpeedToY(pt.Y);

        TooltipText.Text = $"{(int)pt.X}°C · {(int)pt.Y}%";

        // Center the tooltip horizontally above the node
        Canvas.SetLeft(NodeTooltip, px - (NodeTooltip.ActualWidth / 2));
        Canvas.SetTop(NodeTooltip, py - 45); // Offset vertically
    }

    // --- Coordinate Math Helpers ---
    private double TempToX(double temp) => FanCurveGraphHelper.TempToCanvasX(temp, GraphCanvas.ActualWidth, MinTemp, MaxTemp);
    private double XToTemp(double x) => FanCurveGraphHelper.CanvasXToTemp(x, GraphCanvas.ActualWidth, MinTemp, MaxTemp);

    private double SpeedToY(double speed) => FanCurveGraphHelper.SpeedToCanvasY(speed, GraphCanvas.ActualHeight, MinSpeed, MaxSpeed);
    private double YToSpeed(double y) => FanCurveGraphHelper.CanvasYToSpeed(y, GraphCanvas.ActualHeight, MinSpeed, MaxSpeed);
}
