using Apogee.SimCore.Math;

namespace Apogee.SimCore.Orbital;

/// <summary>
/// Classical 64-bit Keplerian orbital elements in the parent body's Y-up inertial frame.
/// Supports elliptical (e &lt; 1) and hyperbolic (e &gt; 1, SemiMajorAxis &lt; 0) trajectories.
/// </summary>
public readonly record struct KeplerElements(
    double SemiMajorAxis,
    double Eccentricity,
    double Inclination,
    double LongitudeOfAscendingNode,
    double ArgumentOfPeriapsis,
    double MeanAnomalyAtEpoch,
    double Epoch,
    double GravitationalParameter)
{
    public bool IsHyperbolic => Eccentricity >= 1.0 || SemiMajorAxis < 0.0;
    public bool IsElliptical => !IsHyperbolic;

    /// <summary>
    /// Semi-latus rectum p = a(1 - e^2) (always positive for non-degenerate conics).
    /// </summary>
    public double SemiLatusRectum => IsHyperbolic
        ? -SemiMajorAxis * (Eccentricity * Eccentricity - 1.0)
        : SemiMajorAxis * (1.0 - Eccentricity * Eccentricity);

    public double PeriapsisRadius => IsHyperbolic
        ? -SemiMajorAxis * (Eccentricity - 1.0)
        : SemiMajorAxis * (1.0 - Eccentricity);

    public double ApoapsisRadius => IsHyperbolic
        ? double.PositiveInfinity
        : SemiMajorAxis * (1.0 + Eccentricity);

    public double SpecificEnergy => -GravitationalParameter / (2.0 * SemiMajorAxis);

    public double MeanMotion
    {
        get
        {
            double absA = System.Math.Abs(SemiMajorAxis);
            return absA > 1e-9 ? System.Math.Sqrt(GravitationalParameter / (absA * absA * absA)) : 0.0;
        }
    }

    public double OrbitalPeriod => IsHyperbolic
        ? double.PositiveInfinity
        : AstroConstants.TwoPi / System.Math.Max(1e-15, MeanMotion);

    public double PeriapsisAltitude(double bodyRadius) => PeriapsisRadius - bodyRadius;
    public double ApoapsisAltitude(double bodyRadius) => IsHyperbolic ? double.PositiveInfinity : ApoapsisRadius - bodyRadius;
}
