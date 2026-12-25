using Apogee.SimCore.Math;
using Godot;

namespace Apogee.Game.Bridge;

/// <summary>
/// Conversion and formatting helpers bridging 64-bit SimCore math with Godot 3D nodes and HUD strings.
/// </summary>
public static class SimMathBridge
{
    public static Vector3 ToGodot(this Vector3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
    public static Vector3d ToSim(this Vector3 v) => new(v.X, v.Y, v.Z);

    public static Quaternion ToGodot(this Quaterniond q) => new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
    public static Quaterniond ToSim(this Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    public static Color ToColor(float[]? rgb, float alpha = 1.0f)
    {
        if (rgb is null || rgb.Length < 3)
            return new Color(0.8f, 0.8f, 0.85f, alpha);
        return new Color(rgb[0], rgb[1], rgb[2], alpha);
    }

    public static string FormatDistance(double meters)
    {
        if (double.IsInfinity(meters) || double.IsNaN(meters))
            return "ESCAPE";
        double abs = System.Math.Abs(meters);
        if (abs >= 1_000_000_000.0) return $"{meters / 1_000_000_000.0:F2} Gm";
        if (abs >= 1_000_000.0) return $"{meters / 1_000_000.0:F2} Mm";
        if (abs >= 10_000.0) return $"{meters / 1_000.0:F1} km";
        if (abs >= 1_000.0) return $"{meters / 1_000.0:F2} km";
        return $"{meters:F0} m";
    }

    public static string FormatSpeed(double metersPerSec)
    {
        if (double.IsNaN(metersPerSec)) return "0.0 m/s";
        return $"{metersPerSec:F1} m/s";
    }

    public static string FormatMass(double kg)
    {
        return kg >= 1000.0 ? $"{kg / 1000.0:F2} t" : $"{kg:F0} kg";
    }

    public static string FormatDuration(double seconds)
    {
        if (double.IsInfinity(seconds) || double.IsNaN(seconds))
            return "--:--";
        bool neg = seconds < 0;
        double s = System.Math.Abs(seconds);
        int days = (int)(s / 21600.0); // 6-hour Aurelia day
        s %= 21600.0;
        int hours = (int)(s / 3600.0);
        s %= 3600.0;
        int mins = (int)(s / 60.0);
        int secs = (int)(s % 60.0);
        string sign = neg ? "-" : "";
        if (days > 0) return $"{sign}{days}d {hours:D2}:{mins:D2}:{secs:D2}";
        if (hours > 0) return $"{sign}{hours:D2}:{mins:D2}:{secs:D2}";
        return $"{sign}{mins:D2}:{secs:D2}";
    }
}
