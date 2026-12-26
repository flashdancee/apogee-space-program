using Apogee.SimCore.Math;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Physics;

public readonly record struct CompoundMassProperties(
    double TotalMassKg,
    double DryMassKg,
    double PropellantMassKg,
    Vector3d CenterOfMassLocal,
    Vector3d DryCenterOfMassLocal,
    Vector3d CenterOfThrustLocal,
    Vector3d CenterOfLiftLocal,
    Matrix3d InertiaTensorLocal,
    double TotalReactionWheelTorqueNm,
    double TotalVacuumThrustNewtons,
    double LowestPointLocalY,
    double HighestPointLocalY);

/// <summary>
/// Computes exact compound rigid-body mass, Wet &amp; Dry Center of Mass (RCS Build Aid),
/// Center of Thrust, Center of Lift, and composite 3x3 Moment of Inertia tensor via the Parallel Axis Theorem.
/// Eliminates KSP 1/2 spring-joint rocket wobble while preserving authentic rotational inertia.
/// </summary>
public static class CompoundBodySolver
{
    public static CompoundMassProperties Compute(VesselGraph vessel)
    {
        if (vessel.PartCount == 0)
        {
            return new CompoundMassProperties(
                TotalMassKg: 1.0,
                DryMassKg: 1.0,
                PropellantMassKg: 0.0,
                CenterOfMassLocal: Vector3d.Zero,
                DryCenterOfMassLocal: Vector3d.Zero,
                CenterOfThrustLocal: Vector3d.Zero,
                CenterOfLiftLocal: Vector3d.Zero,
                InertiaTensorLocal: Matrix3d.Identity,
                TotalReactionWheelTorqueNm: 0.0,
                TotalVacuumThrustNewtons: 0.0,
                LowestPointLocalY: 0.0,
                HighestPointLocalY: 0.0);
        }

        double totalMass = 0.0;
        double dryMass = 0.0;
        Vector3d weightedCom = Vector3d.Zero;
        Vector3d weightedDryCom = Vector3d.Zero;

        double thrustWeight = 0.0;
        Vector3d weightedCot = Vector3d.Zero;

        double liftWeight = 0.0;
        Vector3d weightedCol = Vector3d.Zero;

        double totalRwTorque = 0.0;
        double minY = double.PositiveInfinity;
        double maxY = double.NegativeInfinity;

        foreach (var part in vessel.Parts)
        {
            double s = part.ScaleFactor;
            double m = System.Math.Max(1e-3, part.TotalMassKg);
            double dm = System.Math.Max(1e-3, part.ScaledDryMassKg);
            totalMass += m;
            dryMass += dm;
            weightedCom += part.LocalPosition * m;
            weightedDryCom += part.LocalPosition * dm;
            totalRwTorque += part.Definition.ReactionWheelTorqueNm * s * s;

            double halfH = part.ScaledHeightMeters * 0.5;
            minY = System.Math.Min(minY, part.LocalPosition.Y - halfH);
            maxY = System.Math.Max(maxY, part.LocalPosition.Y + halfH);

            if (part.Definition.Engine is { } eng)
            {
                double tN = eng.MaxThrustVacuumKN * 1000.0 * s * s;
                thrustWeight += tN;
                weightedCot += (part.LocalPosition - new Vector3d(0, halfH, 0)) * tN;
            }

            double aeroW = part.Definition.Wing is { } wSpec
                ? wSpec.WingAreaM2 * s * s * 6.0
                : part.Definition.LiftAreaM2 > 0.0
                    ? part.Definition.LiftAreaM2 * s * s * 4.0
                    : part.Definition.CrossSectionAreaM2 * s * s * part.Definition.DragCoefficient * 0.25;
            liftWeight += aeroW;
            weightedCol += part.LocalPosition * aeroW;
        }

        Vector3d com = weightedCom / totalMass;
        Vector3d dryCom = weightedDryCom / System.Math.Max(1e-3, dryMass);
        Vector3d cot = thrustWeight > 1e-3 ? weightedCot / thrustWeight : com;
        Vector3d col = liftWeight > 1e-6 ? weightedCol / liftWeight : com;

        // Parallel Axis Theorem: I = sum(R * I_part * R^T + m * (|d|^2 * E - d * d^T))
        Matrix3d inertia = Matrix3d.Zero;
        foreach (var part in vessel.Parts)
        {
            double m = System.Math.Max(1e-3, part.TotalMassKg);
            double r = System.Math.Max(0.1, part.ScaledRadiusMeters);
            double h = System.Math.Max(0.1, part.ScaledHeightMeters);

            // Solid cylinder inertia around local Y symmetry axis
            double iY = 0.5 * m * r * r;
            double iXZ = (1.0 / 12.0) * m * (3.0 * r * r + h * h);

            Matrix3d rot = part.LocalRotation.ToMatrix3d();
            Matrix3d iLocal = rot * Matrix3d.FromDiagonal(iXZ, iY, iXZ) * rot.Transposed;

            Vector3d d = part.LocalPosition - com;
            double dSq = d.LengthSquared;
            Matrix3d shift = new(
                m * (dSq - d.X * d.X), -m * d.X * d.Y,        -m * d.X * d.Z,
                -m * d.Y * d.X,        m * (dSq - d.Y * d.Y), -m * d.Y * d.Z,
                -m * d.Z * d.X,        -m * d.Z * d.Y,        m * (dSq - d.Z * d.Z)
            );

            inertia = inertia + iLocal + shift;
        }

        return new CompoundMassProperties(
            TotalMassKg: totalMass,
            DryMassKg: dryMass,
            PropellantMassKg: System.Math.Max(0.0, totalMass - dryMass),
            CenterOfMassLocal: com,
            DryCenterOfMassLocal: dryCom,
            CenterOfThrustLocal: cot,
            CenterOfLiftLocal: col,
            InertiaTensorLocal: inertia,
            TotalReactionWheelTorqueNm: totalRwTorque,
            TotalVacuumThrustNewtons: thrustWeight,
            LowestPointLocalY: double.IsFinite(minY) ? minY : 0.0,
            HighestPointLocalY: double.IsFinite(maxY) ? maxY : 0.0);
    }
}
