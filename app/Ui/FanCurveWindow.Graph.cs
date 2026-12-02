using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Nitrous.Helpers;

using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using Panel = System.Windows.Controls.Panel;

namespace Nitrous.Ui;

public partial class FanCurveWindow
{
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
