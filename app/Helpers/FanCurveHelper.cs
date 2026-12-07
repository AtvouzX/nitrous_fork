using Nitrous.Managers;
using Nitrous.Enums;
using Point = System.Windows.Point;

namespace Nitrous.Helpers;

public static class FanCurveHelper
{
    public const double MinRpm = 1800.0;
    public const double MaxRpm = 5850.0;
    public const int DefaultMaxRpm = 5850;
    public const int MaxPlausibleRpm = 12000;
    public const double MinDutyPercentage = 30.0;
    public const double MaxDutyPercentage = 100.0;
    public const string MaxCpuRpmKey = "MaxCpuRpm";
    public const string MaxGpuRpmKey = "MaxGpuRpm";

    /// <summary>
    /// Converts physical fan tachometer RPM into an estimated duty-cycle percentage (30% - 100%)
    /// using the provided or default ceiling RPM.
    /// Returns 0 if RPM is zero or negative (fan stopped/idle).
    /// </summary>
    public static int RpmToPercentage(int rpm, double maxRpm = MaxRpm)
    {
        if (rpm <= 0) return 0;
        double effectiveMax = Math.Max(maxRpm, MinRpm + 1.0);
        return Math.Clamp(
            (int)Math.Round((rpm - MinRpm) / (effectiveMax - MinRpm) * (MaxDutyPercentage - MinDutyPercentage) +
                            MinDutyPercentage), 0, 100);
    }

    /// <summary>
    /// Pure helper that evaluates whether a newly observed tachometer RPM beats the current calibrated ceiling
    /// while remaining within physically plausible hardware bounds.
    /// </summary>
    public static int TryCalibrateCeiling(int observedRpm, int currentCeiling, out bool updated)
    {
        int baseline = currentCeiling >= DefaultMaxRpm && currentCeiling <= MaxPlausibleRpm
            ? currentCeiling
            : DefaultMaxRpm;

        if (observedRpm > baseline && observedRpm <= MaxPlausibleRpm)
        {
            updated = true;
            return observedRpm;
        }

        updated = false;
        return baseline;
    }

    /// <summary>
    /// Reads the persisted fan RPM ceiling from settings, updates and saves it if the observed RPM
    /// establishes a new valid high-water mark, and returns the active ceiling.
    /// </summary>
    public static int ObserveAndGetCalibratedMaxRpm(string settingKey, int observedRpm)
    {
        int currentCeiling = SettingsManager.GetInt(settingKey, DefaultMaxRpm);
        int newCeiling = TryCalibrateCeiling(observedRpm, currentCeiling, out bool updated);
        if (updated)
        {
            SettingsManager.Save(settingKey, newCeiling);
            LogManager.Info($"Calibrated new fan RPM ceiling for '{settingKey}': {newCeiling} RPM", "FanCurve");
        }
        return newCeiling;
    }

    public static List<Point> GetDefaultCpuCurve(PowerProfile profile) =>
        ToWpfPoints(FanCurvePoints.GetDefaultCpuCurve(profile));

    public static List<Point> GetDefaultGpuCurve(PowerProfile profile) =>
        ToWpfPoints(FanCurvePoints.GetDefaultGpuCurve(profile));

    private static List<Point> ToWpfPoints(IReadOnlyList<FanCurvePoint> source)
    {
        var result = new List<Point>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            result.Add(new Point(source[i].X, source[i].Y));
        }
        return result;
    }

    public static int InterpolateSpeed(IReadOnlyList<Point>? curve, int currentTemp)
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

    public static int GetClampedSpeed(IReadOnlyList<Point>? curve, int currentTemp)
    {
        return Math.Clamp(InterpolateSpeed(curve, currentTemp), 0, 100);
    }

    public static void SaveCurveToRegistry(string keyName, List<Point> points)
    {
        // Ensure points are sorted by temperature (X) before saving
        var sorted = points.OrderBy(p => p.X);
        string data = string.Join(";", sorted.Select(p => $"{(int)p.X},{(int)p.Y}"));
        SettingsManager.Save(keyName, data);
    }

    public static List<Point> LoadCurveFromRegistry(string keyName, List<Point> defaultCurve)
    {
        string data = SettingsManager.Get(keyName, "");
        if (string.IsNullOrEmpty(data)) return [.. defaultCurve];

        try
        {
            var pts = new List<FanCurvePoint>();
            if (FanCurvePoints.TryParsePoints(data, pts))
            {
                return ToWpfPoints(pts);
            }

            return [.. defaultCurve];
        }
        catch (Exception ex)
        {
            LogManager.Debug($"Failed parsing fan curve from registry '{keyName}': {ex.Message}", "FanCurve");
            return [.. defaultCurve];
        }
    }
}
