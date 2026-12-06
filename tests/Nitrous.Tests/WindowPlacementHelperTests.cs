using System;
using Nitrous.Helpers;
using Xunit;

namespace Nitrous.Tests;

public class WindowPlacementHelperTests
{
    private const double AreaL = 0, AreaT = 0, AreaR = 1920, AreaB = 1040;

    [Fact]
    public void Docks_BottomRight_AboveTaskbar()
    {
        var (left, top) = WindowPlacementHelper.ComputeDashboardDock(AreaL, AreaT, AreaR, AreaB, 375, 580);
        Assert.Equal(1920 - 375 - 12, left);
        Assert.Equal(1040 - 580 - 50, top);
    }

    [Fact]
    public void Dock_ClampsInside_SmallWorkArea()
    {
        var (left, top) = WindowPlacementHelper.ComputeDashboardDock(0, 0, 300, 400, 375, 580);
        Assert.Equal(0, left);
        Assert.Equal(0, top);
    }

    [Fact]
    public void PlacesLeftOfDashboard_BottomAligned()
    {
        var (left, top) = WindowPlacementHelper.ComputeCurveEditorPosition(
            1400, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB);
        Assert.Equal(1400 - 880 - 10, left);
        Assert.Equal(410 + 580 - 660, top); // bottom edges flush
    }

    [Fact]
    public void FallsBackRight_WhenNoRoomOnLeft()
    {
        var (left, _) = WindowPlacementHelper.ComputeCurveEditorPosition(
            100, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB);
        Assert.Equal(100 + 375 + 10, left);
    }

    [Fact]
    public void ClampsTop_WhenDashboardNearTaskbar()
    {
        // Dashboard bottom near work-area bottom: editor bottom aligns, never hangs below.
        var (left, top) = WindowPlacementHelper.ComputeCurveEditorPosition(
            1400, 500, 375, 540, 880, 660, AreaL, AreaT, AreaR, AreaB);
        Assert.Equal(1040 - 660, top);
        Assert.True(left + 880 <= AreaR);
    }

    [Fact]
    public void ClampsLeft_WhenFallbackOverflowsRight()
    {
        var (left, _) = WindowPlacementHelper.ComputeCurveEditorPosition(
            700, 410, 375, 580, 880, 660, AreaL, AreaT, 1900, AreaB);
        Assert.Equal(1900 - 880, left);
    }

    [Fact]
    public void FindNearestWorkingAreaIndex_MatchesContainingOrNearestEdge()
    {
        var areas = new (double Left, double Top, double Right, double Bottom)[]
        {
            (-1920, 0, 0, 1032),
            (0, 0, 1920, 1032),
        };

        Assert.Equal(0, WindowPlacementHelper.FindNearestWorkingAreaIndex(areas, -500, 400));
        Assert.Equal(1, WindowPlacementHelper.FindNearestWorkingAreaIndex(areas, 500, 400));
        Assert.Equal(1, WindowPlacementHelper.FindNearestWorkingAreaIndex(areas, 2400, 500));
        Assert.Equal(0, WindowPlacementHelper.FindNearestWorkingAreaIndex(areas, -2400, 500));
        Assert.Equal(-1, WindowPlacementHelper.FindNearestWorkingAreaIndex(Array.Empty<(double, double, double, double)>(), 0, 0));
    }

    [Fact]
    public void ComputeCompanionPosition_FirstCompanion_MatchesCurveEditorPosition()
    {
        var expected = WindowPlacementHelper.ComputeCurveEditorPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB);
        var actual = WindowPlacementHelper.ComputeCompanionPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB, null);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ComputeCompanionPosition_WideScreen_PlacesSecondCompanionSideBySideWithoutOverlap()
    {
        // 2560x1440 working area: two 880px companions fit side-by-side left of dashboard.
        var first = WindowPlacementHelper.ComputeCompanionPosition(
            2173, 770, 375, 580, 880, 660, 0, 0, 2560, 1400, null);
        var existing = new[] { (first.Left, first.Top, 880.0, 660.0) };

        var second = WindowPlacementHelper.ComputeCompanionPosition(
            2173, 770, 375, 580, 880, 660, 0, 0, 2560, 1400, existing);

        Assert.Equal(first.Left - 880 - 10, second.Left);
        Assert.Equal(first.Top, second.Top);
        Assert.True(second.Left >= 0);
    }

    [Fact]
    public void ComputeCompanionPosition_Standard1080p_CascadesSecondAndThirdOutOfWay()
    {
        var first = WindowPlacementHelper.ComputeCompanionPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB, null);
        var existing = new System.Collections.Generic.List<(double, double, double, double)>
        {
            (first.Left, first.Top, 880, 660)
        };

        var second = WindowPlacementHelper.ComputeCompanionPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB, existing);
        existing.Add((second.Left, second.Top, 880, 660));

        var third = WindowPlacementHelper.ComputeCompanionPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB, existing);

        Assert.Equal(first.Left - WindowPlacementHelper.CompanionCascadeStep, second.Left);
        Assert.Equal(first.Top - WindowPlacementHelper.CompanionCascadeStep, second.Top);
        Assert.Equal(first.Left - 2 * WindowPlacementHelper.CompanionCascadeStep, third.Left);
        Assert.Equal(first.Top - 2 * WindowPlacementHelper.CompanionCascadeStep, third.Top);
        Assert.InRange(third.Left, AreaL, AreaR - 880);
        Assert.InRange(third.Top, AreaT, AreaB - 660);
    }

    [Fact]
    public void ComputeCompanionPosition_WhenFirstDraggedAway_ReusesPrimaryDockSlot()
    {
        // User dragged first companion to the far left of the screen.
        var existing = new[] { (20.0, 20.0, 880.0, 660.0) };

        var expected = WindowPlacementHelper.ComputeCurveEditorPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB);
        var second = WindowPlacementHelper.ComputeCompanionPosition(
            1533, 410, 375, 580, 880, 660, AreaL, AreaT, AreaR, AreaB, existing);

        Assert.Equal(expected, second);
    }

    [Fact]
    public void ComputeCompanionPosition_SmallScreen_ThreeCompanionsRemainDistinctAndOnScreen()
    {
        double areaR = 1366, areaB = 728;
        var positions = new System.Collections.Generic.List<(double Left, double Top, double Width, double Height)>();

        for (int i = 0; i < 3; i++)
        {
            var (left, top) = WindowPlacementHelper.ComputeCompanionPosition(
                979, 98, 375, 580, 880, 660, 0, 0, areaR, areaB, positions);
            Assert.InRange(left, 0, areaR - 880);
            Assert.InRange(top, 0, areaB - 660);
            foreach (var p in positions)
            {
                Assert.True(Math.Abs(left - p.Left) >= WindowPlacementHelper.CompanionOriginTolerance
                            || Math.Abs(top - p.Top) >= WindowPlacementHelper.CompanionOriginTolerance);
            }
            positions.Add((left, top, 880, 660));
        }
    }
}
