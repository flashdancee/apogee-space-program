using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;

namespace Apogee.SimCore.Celestial;

public readonly record struct LocalSurfaceFrame(Vector3d East, Vector3d North, Vector3d Up);

/// <summary>
/// Data-driven celestial body (star, planet, or moon) orbiting its parent body on exact Keplerian rails.
/// </summary>
public sealed class CelestialBody
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? ParentId { get; init; }
    public bool IsStar { get; init; }
    public bool IsHomeworld { get; init; }

    public double RadiusMeters { get; init; }
    public double SurfaceGravity { get; init; }
    public double GravitationalParameter { get; init; }
    public double MassKg => GravitationalParameter / AstroConstants.G;

    public double RotationPeriodSeconds { get; init; } = 21600.0;
    public double InitialRotationDeg { get; init; }
    public double SphereOfInfluenceRadius { get; internal set; } = double.PositiveInfinity;

    public AtmosphereModel Atmosphere { get; init; } = AtmosphereModel.Vacuum;
    public KeplerElements? Orbit { get; internal set; }

    // Visual & procedural terrain parameters
    public float[] SurfaceColorRgb { get; init; } = [0.35f, 0.55f, 0.35f];
    public float[] OceanOrLowlandColorRgb { get; init; } = [0.08f, 0.25f, 0.55f];
    public float[] HighlandColorRgb { get; init; } = [0.72f, 0.72f, 0.75f];
    public float[] AtmosphereColorRgb { get; init; } = [0.35f, 0.62f, 1.0f];
    public bool HasOcean { get; init; }
    public double TerrainHeightScaleMeters { get; init; } = 2500.0;
    public int TerrainSeed { get; init; } = 42;
    public double ScienceMultiplierSurface { get; init; } = 1.0;
    public double ScienceMultiplierSpaceLow { get; init; } = 1.0;
    public double ScienceMultiplierSpaceHigh { get; init; } = 1.5;
    public double SpaceHighThresholdMeters { get; init; } = 250_000.0;

    public CelestialBody? Parent { get; internal set; }
    public List<CelestialBody> Children { get; } = [];

    /// <summary>
    /// Angular rotation speed around +Y (rad/s). Positive rotates counterclockwise viewed from north (+Y).
    /// </summary>
    public double AngularVelocityRadPerSec =>
        System.Math.Abs(RotationPeriodSeconds) > 1e-6
            ? AstroConstants.TwoPi / RotationPeriodSeconds
            : 0.0;

    public double GetRotationAngleRad(double ut) =>
        InitialRotationDeg * AstroConstants.DegToRad + AngularVelocityRadPerSec * ut;

    public (Vector3d Position, Vector3d Velocity) GetRelativeStateAt(double ut)
    {
        if (Orbit is null)
            return (Vector3d.Zero, Vector3d.Zero);
        return OrbitSolver.ToStateVectors(Orbit.Value, ut);
    }

    public Vector3d GetRelativePositionAt(double ut) => GetRelativeStateAt(ut).Position;

    public (Vector3d Position, Vector3d Velocity) GetHeliocentricStateAt(double ut)
    {
        var (relPos, relVel) = GetRelativeStateAt(ut);
        if (Parent is null)
            return (relPos, relVel);

        var (parentPos, parentVel) = Parent.GetHeliocentricStateAt(ut);
        return (parentPos + relPos, parentVel + relVel);
    }

    /// <summary>
    /// Inverse-square gravitational acceleration vector (m/s^2) at position relative to this body's center.
    /// </summary>
    public Vector3d GetGravityAcceleration(Vector3d relativePosition)
    {
        double rSq = relativePosition.LengthSquared;
        double minR = RadiusMeters * 0.25;
        if (rSq < minR * minR)
            rSq = minR * minR;

        double r = System.Math.Sqrt(rSq);
        return relativePosition * (-GravitationalParameter / (rSq * r));
    }

    /// <summary>
    /// Linear velocity of the rotating planetary surface/atmosphere at a body-relative position.
    /// </summary>
    public Vector3d GetRotatingFrameVelocity(Vector3d relativePosition)
    {
        Vector3d omega = new(0.0, AngularVelocityRadPerSec, 0.0);
        return Vector3d.Cross(omega, relativePosition);
    }

    /// <summary>
    /// Computes local East, North, Up unit vectors at a body-relative position in Y-up coordinates.
    /// </summary>
    public static LocalSurfaceFrame GetLocalSurfaceFrame(Vector3d relativePosition)
    {
        Vector3d up = relativePosition.Normalized;
        if (up.LengthSquared < 0.5)
            up = Vector3d.UnitX;

        Vector3d north = Vector3d.ProjectOnPlane(Vector3d.UnitY, up).Normalized;
        if (north.LengthSquared < 0.5)
            north = Vector3d.UnitX;

        // Right-handed Y-up: North x Up = East (at +X: +Y x +X = -Z)
        Vector3d east = Vector3d.Cross(north, up).Normalized;
        return new LocalSurfaceFrame(east, north, up);
    }

    /// <summary>
    /// Deterministic analytical terrain height offset (meters above RadiusMeters) shared by
    /// both SimCore collision checks and Godot's Cube-Sphere terrain generator.
    /// </summary>
    public double SampleTerrainHeightMeters(Vector3d unitDirection)
    {
        if (IsStar || TerrainHeightScaleMeters <= 0.0)
            return 0.0;

        // Flatten launchpad zone on homeworld around equatorial (1, 0, 0) within ~1.2 degrees
        if (IsHomeworld)
        {
            double dotPad = Vector3d.Dot(unitDirection.Normalized, Vector3d.UnitX);
            if (dotPad > 0.99975)
                return 12.0; // Flat coastal launchpad plateau 12 m ASL
        }

        Vector3d d = unitDirection.Normalized;
        double s = TerrainSeed * 1.137;
        double h1 = System.Math.Sin(d.X * 5.0 + s) * System.Math.Cos(d.Y * 4.3 - s) * System.Math.Sin(d.Z * 5.1 + s * 0.5);
        double h2 = System.Math.Sin(d.X * 13.7 - s * 1.7) * System.Math.Sin(d.Y * 11.9 + s) * System.Math.Cos(d.Z * 14.3);
        double h3 = System.Math.Cos(d.X * 31.1 + d.Z * 29.7 + s) * System.Math.Sin(d.Y * 27.3);

        double combined = 0.58 * h1 + 0.28 * h2 + 0.14 * h3;

        if (!HasOcean)
        {
            // Add crater-like modulation for airless moons
            double ridge = System.Math.Abs(System.Math.Sin((d.X * 9.3 + d.Z * 8.7 + s) * 1.4));
            combined = combined * 0.7 + (ridge - 0.5) * 0.5;
            return System.Math.Max(0.0, (combined + 0.5) * TerrainHeightScaleMeters);
        }

        // Homeworld with oceans clamped at 0 m sea level
        double rawMeters = (combined + 0.12) * TerrainHeightScaleMeters;
        return System.Math.Max(0.0, rawMeters);
    }

    public double GetSurfaceRadiusAt(Vector3d unitDirection) =>
        RadiusMeters + SampleTerrainHeightMeters(unitDirection);

    public double GetAltitudeAboveSeaLevel(Vector3d relativePosition) =>
        relativePosition.Length - RadiusMeters;

    public double GetAltitudeAboveTerrain(Vector3d relativePosition, double ut)
    {
        Vector3d bodyFixedDir = RotateToBodyFixed(relativePosition.Normalized, ut);
        return relativePosition.Length - GetSurfaceRadiusAt(bodyFixedDir);
    }

    public Vector3d RotateToBodyFixed(Vector3d inertialDir, double ut)
    {
        double angle = -GetRotationAngleRad(ut);
        return Quaterniond.FromAxisAngle(Vector3d.UnitY, angle).Rotate(inertialDir);
    }

    public Vector3d RotateToInertial(Vector3d bodyFixedDir, double ut)
    {
        double angle = GetRotationAngleRad(ut);
        return Quaterniond.FromAxisAngle(Vector3d.UnitY, angle).Rotate(bodyFixedDir);
    }
}
