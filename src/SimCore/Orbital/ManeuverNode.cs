using Apogee.SimCore.Math;

namespace Apogee.SimCore.Orbital;

/// <summary>
/// Represents a player-planned orbital maneuver burn decomposed in the Prograde / Normal / RadialOut frame.
/// </summary>
public sealed class ManeuverNode
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public double BurnUt { get; set; }
    public double ProgradeDeltaV { get; set; }
    public double NormalDeltaV { get; set; }
    public double RadialDeltaV { get; set; }

    public double TotalDeltaV => System.Math.Sqrt(
        ProgradeDeltaV * ProgradeDeltaV +
        NormalDeltaV * NormalDeltaV +
        RadialDeltaV * RadialDeltaV);

    /// <summary>
    /// Computes the inertial Delta-V vector at the maneuver's orbital state (r, v).
    /// </summary>
    public Vector3d GetInertialDeltaV(Vector3d position, Vector3d velocity)
    {
        OrbitalFrame frame = OrbitSolver.ComputeOrbitalFrame(position, velocity);
        return frame.Prograde * ProgradeDeltaV
             + frame.Normal * NormalDeltaV
             + frame.RadialOut * RadialDeltaV;
    }

    /// <summary>
    /// Applies an impulsive burn to the given state vector.
    /// </summary>
    public Vector3d ApplyBurn(Vector3d position, Vector3d velocity) =>
        velocity + GetInertialDeltaV(position, velocity);

    /// <summary>
    /// Estimates finite burn duration in seconds using the Tsiolkovsky rocket equation
    /// (accounting for mass depletion during the burn).
    /// </summary>
    public double EstimateBurnDurationSeconds(double initialMassKg, double thrustNewtons, double ispSeconds)
    {
        double dv = TotalDeltaV;
        if (dv <= 1e-6 || thrustNewtons <= 1e-3 || initialMassKg <= 1e-3 || ispSeconds <= 1.0)
            return 0.0;

        double ve = ispSeconds * AstroConstants.StandardGravity;
        double massFlowRate = thrustNewtons / ve;
        double propellantBurned = initialMassKg * (1.0 - System.Math.Exp(-dv / ve));
        return propellantBurned / massFlowRate;
    }
}
