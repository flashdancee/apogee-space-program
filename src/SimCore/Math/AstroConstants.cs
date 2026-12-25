namespace Apogee.SimCore.Math;

/// <summary>
/// Physical and mathematical constants used throughout the 64-bit simulation core.
/// </summary>
public static class AstroConstants
{
    public const double G = 6.67430e-11;
    public const double StandardGravity = 9.80665;
    public const double TwoPi = System.Math.PI * 2.0;
    public const double HalfPi = System.Math.PI * 0.5;
    public const double DegToRad = System.Math.PI / 180.0;
    public const double RadToDeg = 180.0 / System.Math.PI;
    public const double SeaLevelPressurePa = 101325.0;
    public const double SpecificGasConstantAir = 287.05;
    public const double GammaAir = 1.4;
}
