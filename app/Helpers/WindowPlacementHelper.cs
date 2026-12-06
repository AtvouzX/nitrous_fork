using System;
using System.Collections.Generic;

namespace Nitrous.Helpers;

/// <summary>
/// Pure window-placement math: keep popups fully inside the working area.
/// </summary>
public static class WindowPlacementHelper
{
    public const double DashboardRightMargin = 12;
    public const double DashboardBottomMargin = 50;
    public const double CompanionCascadeStep = 44;
    public const double CompanionOriginTolerance = 28;

    /// <summary>
    /// Docks the dashboard bottom-right inside the given working area
    /// (taskbar already excluded), clamping fully on-screen.
    /// </summary>
    public static (double Left, double Top) ComputeDashboardDock(
        double areaLeft, double areaTop, double areaRight, double areaBottom,
        double dashWidth, double dashHeight)
    {
        double left = areaRight - dashWidth - DashboardRightMargin;
        double top = areaBottom - dashHeight - DashboardBottomMargin;
        left = Math.Clamp(left, areaLeft, Math.Max(areaLeft, areaRight - dashWidth));
        top = Math.Clamp(top, areaTop, Math.Max(areaTop, areaBottom - dashHeight));
        return (left, top);
    }

    public static (double Left, double Top) ComputeCurveEditorPosition(
        double dashLeft, double dashTop, double dashWidth, double dashHeight,
        double curveWidth, double curveHeight,
        double areaLeft, double areaTop, double areaRight, double areaBottom)
    {
        double left = dashLeft - curveWidth - 10;
        if (left < areaLeft || left + curveWidth > areaRight)
            left = dashLeft + dashWidth + 10;
        left = Math.Clamp(left, areaLeft, Math.Max(areaLeft, areaRight - curveWidth));

        // Bottom-align with dashboard so the taller editor never hangs off-screen.
        double top = dashTop + dashHeight - curveHeight;
        top = Math.Clamp(top, areaTop, Math.Max(areaTop, areaBottom - curveHeight));
        return (left, top);
    }

    /// <summary>
    /// Computes the position for a companion window relative to the dashboard,
    /// placing it side-by-side when wide screen room exists or cascading out of
    /// the way when other companion windows are already open.
    /// </summary>
    public static (double Left, double Top) ComputeCompanionPosition(
        double dashLeft, double dashTop, double dashWidth, double dashHeight,
        double companionWidth, double companionHeight,
        double areaLeft, double areaTop, double areaRight, double areaBottom,
        IReadOnlyList<(double Left, double Top, double Width, double Height)>? existingCompanions)
    {
        var (baseLeft, baseTop) = ComputeCurveEditorPosition(
            dashLeft, dashTop, dashWidth, dashHeight,
            companionWidth, companionHeight,
            areaLeft, areaTop, areaRight, areaBottom);

        if (existingCompanions == null || existingCompanions.Count == 0)
        {
            return (baseLeft, baseTop);
        }

        var baseRect = (baseLeft, baseTop, companionWidth, companionHeight);
        if (!OverlapsAny(baseRect, existingCompanions))
        {
            return (baseLeft, baseTop);
        }

        // Wide-screen side-by-side: place immediately left of the leftmost open companion.
        double minExistingLeft = double.MaxValue;
        for (int i = 0; i < existingCompanions.Count; i++)
        {
            if (existingCompanions[i].Left < minExistingLeft)
                minExistingLeft = existingCompanions[i].Left;
        }

        double sideLeft = minExistingLeft - companionWidth - 10;
        var sideRect = (sideLeft, baseTop, companionWidth, companionHeight);
        var dashRect = (dashLeft, dashTop, dashWidth, dashHeight);
        if (sideLeft >= areaLeft
            && sideLeft + companionWidth <= areaRight
            && !OverlapsAny(sideRect, existingCompanions)
            && !RectsOverlap(sideRect, dashRect))
        {
            return (sideLeft, baseTop);
        }

        if (!IsNearAnyOrigin(baseLeft, baseTop, existingCompanions))
        {
            return (baseLeft, baseTop);
        }

        double maxLeft = Math.Max(areaLeft, areaRight - companionWidth);
        double maxTop = Math.Max(areaTop, areaBottom - companionHeight);

        for (int k = 1; k <= 10; k++)
        {
            double candLeft = Math.Clamp(baseLeft - k * CompanionCascadeStep, areaLeft, maxLeft);
            double candTop = Math.Clamp(baseTop - k * CompanionCascadeStep, areaTop, maxTop);
            if (!IsNearAnyOrigin(candLeft, candTop, existingCompanions))
            {
                return (candLeft, candTop);
            }
        }

        // Small-screen fallback when up-left clamping hits the top-left corner.
        for (int k = 1; k <= 10; k++)
        {
            double candLeft = Math.Clamp(areaLeft + k * CompanionCascadeStep, areaLeft, maxLeft);
            double candTop = Math.Clamp(areaTop + (k % 3) * 28, areaTop, maxTop);
            if (!IsNearAnyOrigin(candLeft, candTop, existingCompanions))
            {
                return (candLeft, candTop);
            }
        }

        return (
            Math.Clamp(baseLeft - CompanionCascadeStep, areaLeft, maxLeft),
            Math.Clamp(baseTop - CompanionCascadeStep, areaTop, maxTop));
    }

    private static bool OverlapsAny(
        (double Left, double Top, double Width, double Height) candidate,
        IReadOnlyList<(double Left, double Top, double Width, double Height)> others)
    {
        for (int i = 0; i < others.Count; i++)
        {
            if (RectsOverlap(candidate, others[i])) return true;
        }
        return false;
    }

    private static bool RectsOverlap(
        (double Left, double Top, double Width, double Height) a,
        (double Left, double Top, double Width, double Height) b)
    {
        return a.Left < b.Left + b.Width
            && a.Left + a.Width > b.Left
            && a.Top < b.Top + b.Height
            && a.Top + a.Height > b.Top;
    }

    private static bool IsNearAnyOrigin(
        double left, double top,
        IReadOnlyList<(double Left, double Top, double Width, double Height)> others)
    {
        for (int i = 0; i < others.Count; i++)
        {
            if (Math.Abs(left - others[i].Left) < CompanionOriginTolerance
                && Math.Abs(top - others[i].Top) < CompanionOriginTolerance)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns the index of the working area containing or closest to (pointX, pointY),
    /// or -1 if the list is empty.
    /// </summary>
    public static int FindNearestWorkingAreaIndex(
        IReadOnlyList<(double Left, double Top, double Right, double Bottom)> areas,
        double pointX, double pointY)
    {
        if (areas == null || areas.Count == 0) return -1;

        int bestIndex = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            if (pointX >= area.Left && pointX < area.Right && pointY >= area.Top && pointY < area.Bottom)
            {
                return i;
            }

            double dx = pointX < area.Left ? area.Left - pointX
                : pointX > area.Right ? pointX - area.Right : 0;
            double dy = pointY < area.Top ? area.Top - pointY
                : pointY > area.Bottom ? pointY - area.Bottom : 0;
            double dist = dx * dx + dy * dy;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIndex = i;
            }
        }

        return bestIndex;
    }
}
