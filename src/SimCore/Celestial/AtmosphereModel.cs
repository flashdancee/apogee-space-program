using Apogee.SimCore.Math;

namespace Apogee.SimCore.Celestial;

/// <summary>
/// Data-driven planetary atmosphere model with smooth fade-out to vacuum at AtmosphereHeightMeters.
/// </summary>
public sealed class AtmosphereModel
{
    public bool HasAtmosphere { get; init; }
    public double HeightMeters { get; init; }
    public double SeaLevelPressurePa { get; init; }
    public double SeaLevelTemperatureK { get; init; }
    public double ScaleHeightMeters { get; init; }
    public double MolarMassKgPerMol { get; init; } = 0.0289644;

    public static AtmosphereModel Vacuum => new()
    {
        HasAtmosphere = false,
        HeightMeters = 0.0,
        SeaLevelPressurePa = 0.0,
        SeaLevelTemperatureK = 2.7,
        ScaleHeightMeters = 1.0
    };

    /// <summary>
    /// Atmospheric static pressure in Pascals at given altitude above sea level.
    /// Applies a smooth cubic taper over the top 10% of the atmosphere so pressure reaches exactly 0 at the cutoff.
    /// </summary>
    public double GetPressurePa(double altitudeMeters)
    {
        if (!HasAtmosphere || altitudeMeters >= HeightMeters)
            return 0.0;

        double alt = System.Math.Max(0.0, altitudeMeters);
        double raw = SeaLevelPressurePa * System.Math.Exp(-alt / System.Math.Max(1.0, ScaleHeightMeters));

        double fadeStart = HeightMeters * 0.90;
        if (alt > fadeStart)
        {
            double t = System.Math.Clamp((alt - fadeStart) / (HeightMeters - fadeStart), 0.0, 1.0);
            double smooth = 1.0 - (3.0 * t * t - 2.0 * t * t * t);
            return raw * smooth;
        }
        return raw;
    }

    /// <summary>
    /// Atmospheric pressure in standard Earth/Aurelia atmospheres (1.0 = 101,325 Pa).
    /// </summary>
    public double GetPressureAtm(double altitudeMeters) =>
        GetPressurePa(altitudeMeters) / AstroConstants.SeaLevelPressurePa;

    /// <summary>
    /// Simplified tropospheric/stratospheric temperature profile in Kelvin.
    /// </summary>
    public double GetTemperatureK(double altitudeMeters)
    {
        if (!HasAtmosphere || altitudeMeters >= HeightMeters)
            return 4.0;

        double alt = System.Math.Max(0.0, altitudeMeters);
        double ratio = alt / System.Math.Max(1.0, HeightMeters);
        if (ratio < 0.20)
        {
            // Troposphere lapse
            return SeaLevelTemperatureK * (1.0 - 0.24 * (ratio / 0.20));
        }
        if (ratio < 0.65)
        {
            // Stratosphere slight warming
            double s = (ratio - 0.20) / 0.45;
            return SeaLevelTemperatureK * (0.76 + 0.14 * s);
        }
        else
        {
            // Mesosphere cooling
            double s = (ratio - 0.65) / 0.35;
            return SeaLevelTemperatureK * (0.90 - 0.25 * s);
        }
    }

    /// <summary>
    /// Air density in kg/m^3 via ideal gas law rho = P / (R_specific * T).
    /// </summary>
    public double GetDensityKgPerM3(double altitudeMeters)
    {
        double pressure = GetPressurePa(altitudeMeters);
        if (pressure <= 0.0)
            return 0.0;

        double temp = System.Math.Max(50.0, GetTemperatureK(altitudeMeters));
        double rSpecific = 8.314462618 / System.Math.Max(0.001, MolarMassKgPerMol);
        return pressure / (rSpecific * temp);
    }

    /// <summary>
    /// Local speed of sound in m/s for Mach drag calculation.
    /// </summary>
    public double GetSpeedOfSound(double altitudeMeters)
    {
        double temp = System.Math.Max(50.0, GetTemperatureK(altitudeMeters));
        double rSpecific = 8.314462618 / System.Math.Max(0.001, MolarMassKgPerMol);
        return System.Math.Sqrt(AstroConstants.GammaAir * rSpecific * temp);
    }
}
