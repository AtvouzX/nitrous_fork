using System;
using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Managers;

namespace Nitrous.Helpers;

/// <summary>
/// WPF-free fan curve point so background Tray code never loads <c>WindowsBase.dll</c>.
/// </summary>
public readonly record struct FanCurvePoint(double X, double Y);

public static class FanCurvePoints
{
    public static List<FanCurvePoint> GetDefaultCpuCurve(PowerProfile profile)
    {
        return profile switch
        {
            PowerProfile.Eco or PowerProfile.Quiet => [new(30, 20), new(50, 30), new(70, 45), new(85, 60), new(100, 70)],
            PowerProfile.Performance => [new(30, 40), new(45, 50), new(60, 70), new(80, 90), new(100, 100)],
            PowerProfile.Turbo => [new(30, 50), new(45, 65), new(60, 80), new(75, 100), new(100, 100)],
            _ => [new(30, 20), new(45, 35), new(60, 50), new(75, 70), new(100, 100)] // Balanced
        };
    }

    public static List<FanCurvePoint> GetDefaultGpuCurve(PowerProfile profile)
    {
        return profile switch
        {
            PowerProfile.Eco or PowerProfile.Quiet => [new(30, 20), new(50, 35), new(70, 50), new(85, 65), new(100, 75)],
            PowerProfile.Performance => [new(30, 40), new(45, 55), new(60, 75), new(80, 95), new(100, 100)],
            PowerProfile.Turbo => [new(30, 50), new(45, 70), new(60, 85), new(75, 100), new(100, 100)],
            _ => [new(30, 20), new(45, 40), new(60, 55), new(75, 75), new(100, 100)] // Balanced
        };
    }

    public static int InterpolateSpeed(IReadOnlyList<FanCurvePoint>? curve, int currentTemp)
    {
        if (curve == null || curve.Count == 0) return 50;

        if (currentTemp <= curve[0].X) return (int)curve[0].Y;
        if (currentTemp >= curve[^1].X) return (int)curve[^1].Y;

        for (int i = 0; i < curve.Count - 1; i++)
        {
            if (currentTemp >= curve[i].X && currentTemp <= curve[i + 1].X)
            {
                double span = curve[i + 1].X - curve[i].X;
                if (span == 0) return (int)curve[i].Y;

                double t = (currentTemp - curve[i].X) / span;
                return (int)Math.Round(curve[i].Y + t * (curve[i + 1].Y - curve[i].Y));
            }
        }

        return (int)curve[^1].Y;
    }

    public static int GetClampedSpeed(IReadOnlyList<FanCurvePoint>? curve, int currentTemp)
    {
        return Math.Clamp(InterpolateSpeed(curve, currentTemp), 0, 100);
    }

    public static List<FanCurvePoint> LoadCurveFromRegistry(string keyName, List<FanCurvePoint> defaultCurve)
    {
        string data = SettingsManager.GetString(keyName, "");
        if (string.IsNullOrEmpty(data)) return [.. defaultCurve];

        try
        {
            var pts = new List<FanCurvePoint>();
            if (TryParsePoints(data, pts))
            {
                return pts;
            }

            return [.. defaultCurve];
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Failed parsing fan curve from registry '{keyName}': {ex.Message}", "FanCurve");
            return [.. defaultCurve];
        }
    }

    internal static bool TryParsePoints(string data, List<FanCurvePoint> output)
    {
        foreach (var pair in data.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y))
            {
                output.Add(new FanCurvePoint(x, y));
            }
        }

        if (output.Count < 2)
        {
            return false;
        }

        output.Sort((a, b) => a.X.CompareTo(b.X));
        return true;
    }
}
