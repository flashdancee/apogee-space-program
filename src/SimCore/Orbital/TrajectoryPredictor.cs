using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Orbital;

public sealed record LandingPrediction(
    bool WillImpact,
    double TimeToImpactSeconds,
    Vector3d ImpactPositionBodyFixed,
    Vector3d ImpactPositionInertial,
    double ImpactSpeedMs,
    double DistanceFromSpaceCenterMeters,
    double EstimatedRecoveryRefundFraction,
    double PeakDecelerationG);

public sealed record BurnGuidanceTelemetry(
    bool HasManeuverGuidance,
    double ManeuverBurnDurationSeconds,
    double StartBurnInSeconds,
    bool HasSuicideBurnGuidance,
    double TimeToImpactSeconds,
    double SuicideBurnDurationSeconds,
    double SuicideBurnStartInSeconds,
    double SuicideBurnDeltaV);

public sealed record TransferWindowInfo(
    string TargetBodyId,
    string TargetBodyName,
    double CurrentPhaseAngleDeg,
    double OptimalPhaseAngleDeg,
    double PhaseErrorDeg,
    double TimeToWindowSeconds,
    double EjectionDeltaVMs,
    double CaptureDeltaVMs,
    double TransferDurationSeconds);

/// <summary>
/// Combines three classic KSP flight-guidance QoL mods in pure 64-bit SimCore math:
/// 1. Trajectories: RK4 atmospheric drag + rotating-body landing point prediction
/// 2. BetterBurnTime: Split-burn maneuver countdown &amp; airless Suicide Burn timer
/// 3. Transfer Window Planner: Phase-angle Hohmann transfer calculator for moons
/// </summary>
public static class TrajectoryPredictor
{
    /// <summary>
    /// Trajectories mod equivalent: propagates the vessel forward through gravity, atmospheric drag,
    /// and planetary rotation to predict the exact surface touchdown coordinates and KSC refund fraction.
    /// </summary>
    public static LandingPrediction PredictLanding(
        CelestialBody body,
        Vector3d vesselPosInertial,
        Vector3d vesselVelInertial,
        double currentUt,
        VesselGraph vessel,
        Vector3d? spaceCenterBodyFixed = null,
        int maxSteps = 220,
        double maxHorizonSeconds = 2400.0)
    {
        var massProps = CompoundBodySolver.Compute(vessel);
        double massKg = System.Math.Max(50.0, massProps.TotalMassKg);
        double dragAreaCd = vessel.Parts.Sum(p =>
        {
            double s = p.ScaleFactor;
            double area = p.Definition.CrossSectionAreaM2 * s * s;
            double cd = p.Definition.DragCoefficient;
            double chuteArea = p.ParachuteState is ParachuteState.Armed or ParachuteState.SemiDeployed or ParachuteState.FullyDeployed
                ? p.Definition.ParachuteAreaM2 * 0.65
                : 0.0;
            return area * cd + chuteArea * 1.4;
        });
        dragAreaCd = System.Math.Max(0.25, dragAreaCd);

        Vector3d pos = vesselPosInertial;
        Vector3d vel = vesselVelInertial;
        double t = 0.0;
        double peakG = 0.0;

        Vector3d kscFixed = spaceCenterBodyFixed ?? (Vector3d.UnitX * body.RadiusMeters);

        for (int step = 0; step < maxSteps && t < maxHorizonSeconds; step++)
        {
            double r = pos.Length;
            double altAsl = r - body.RadiusMeters;
            if (altAsl <= 15.0)
            {
                Vector3d impFixed = body.RotateToBodyFixed(pos, currentUt + t);
                double distKsc = Vector3d.Distance(impFixed, kscFixed);
                double refund = ScienceLedger.ComputeRecoveryRefundFraction(distKsc, body.RadiusMeters);
                Vector3d surfVel = vel - body.GetRotatingFrameVelocity(pos);
                return new LandingPrediction(
                    WillImpact: true,
                    TimeToImpactSeconds: t,
                    ImpactPositionBodyFixed: impFixed,
                    ImpactPositionInertial: pos,
                    ImpactSpeedMs: surfVel.Length,
                    DistanceFromSpaceCenterMeters: distKsc,
                    EstimatedRecoveryRefundFraction: refund,
                    PeakDecelerationG: peakG);
            }

            // Adaptive timestep: fine in atmosphere / low altitude, coarse in vacuum
            bool inAtmo = body.Atmosphere.HasAtmosphere && altAsl < body.Atmosphere.HeightMeters;
            double dt = inAtmo
                ? (altAsl < 15_000.0 ? 2.5 : 5.0)
                : (altAsl < 40_000.0 ? 8.0 : 18.0);

            Vector3d Accel(Vector3d p, Vector3d v)
            {
                Vector3d g = body.GetGravityAcceleration(p);
                double alt = p.Length - body.RadiusMeters;
                if (!body.Atmosphere.HasAtmosphere || alt >= body.Atmosphere.HeightMeters)
                    return g;
                double rho = body.Atmosphere.GetDensityKgPerM3(alt);
                Vector3d vAir = v - body.GetRotatingFrameVelocity(p);
                double spd = vAir.Length;
                if (spd < 0.1 || rho <= 0.0) return g;
                double dragMag = 0.5 * rho * spd * spd * dragAreaCd;
                Vector3d aDrag = -(vAir / spd) * (dragMag / massKg);
                double gDecel = aDrag.Length / AstroConstants.StandardGravity;
                if (gDecel > peakG) peakG = gDecel;
                return g + aDrag;
            }

            // Classic RK4 step
            Vector3d k1v = Accel(pos, vel);
            Vector3d k1p = vel;

            Vector3d k2v = Accel(pos + k1p * (0.5 * dt), vel + k1v * (0.5 * dt));
            Vector3d k2p = vel + k1v * (0.5 * dt);

            Vector3d k3v = Accel(pos + k2p * (0.5 * dt), vel + k2v * (0.5 * dt));
            Vector3d k3p = vel + k2v * (0.5 * dt);

            Vector3d k4v = Accel(pos + k3p * dt, vel + k3v * dt);
            Vector3d k4p = vel + k3v * dt;

            Vector3d nextPos = pos + (k1p + k2p * 2.0 + k3p * 2.0 + k4p) * (dt / 6.0);
            Vector3d nextVel = vel + (k1v + k2v * 2.0 + k3v * 2.0 + k4v) * (dt / 6.0);

            // Check impact crossing during this step
            if (nextPos.Length - body.RadiusMeters <= 15.0)
            {
                double alt0 = pos.Length - body.RadiusMeters;
                double alt1 = nextPos.Length - body.RadiusMeters;
                double frac = System.Math.Clamp((alt0 - 15.0) / System.Math.Max(1.0, alt0 - alt1), 0.0, 1.0);
                double hitT = t + dt * frac;
                Vector3d hitPos = pos + (nextPos - pos) * frac;
                Vector3d hitVel = vel + (nextVel - vel) * frac;
                Vector3d impFixed = body.RotateToBodyFixed(hitPos, currentUt + hitT);
                double distKsc = Vector3d.Distance(impFixed, kscFixed);
                double refund = ScienceLedger.ComputeRecoveryRefundFraction(distKsc, body.RadiusMeters);
                double impSpd = (hitVel - body.GetRotatingFrameVelocity(hitPos)).Length;
                return new LandingPrediction(true, hitT, impFixed, hitPos, impSpd, distKsc, refund, peakG);
            }

            pos = nextPos;
            vel = nextVel;
            t += dt;

            // Abort early if clearly escaping or in stable high orbit
            if (r > body.SphereOfInfluenceRadius)
                break;
        }

        return new LandingPrediction(false, double.NaN, Vector3d.Zero, Vector3d.Zero, 0.0, 0.0, 0.0, peakG);
    }

    /// <summary>
    /// BetterBurnTime equivalent: computes split-burn maneuver countdown and airless Suicide Burn timing.
    /// </summary>
    public static BurnGuidanceTelemetry ComputeBurnGuidance(
        CelestialBody body,
        Vector3d vesselPos,
        Vector3d vesselVel,
        double altitudeAgl,
        bool isLanded,
        VesselGraph vessel,
        ManeuverNode? maneuver,
        double currentUt)
    {
        var massProps = CompoundBodySolver.Compute(vessel);
        double massKg = System.Math.Max(50.0, massProps.TotalMassKg);

        // Compute aggregate available thrust & weighted vacuum Isp
        double totalThrustN = 0.0;
        double weightedMdot = 0.0;
        var activeEngines = vessel.Parts.Where(p => p.IsEngineActive && p.Definition.Engine is not null).ToList();
        if (activeEngines.Count == 0)
            activeEngines = vessel.Parts.Where(p => p.Definition.Engine is not null).Take(4).ToList();

        foreach (var p in activeEngines)
        {
            var eng = p.Definition.Engine!;
            double thrustN = eng.MaxThrustVacuumKN * 1000.0 * p.ScaleFactor * p.ScaleFactor;
            totalThrustN += thrustN;
            weightedMdot += thrustN / System.Math.Max(1.0, eng.IspVacuum * AstroConstants.StandardGravity);
        }
        double effIsp = weightedMdot > 1e-6 ? totalThrustN / (weightedMdot * AstroConstants.StandardGravity) : 300.0;

        bool hasMan = false;
        double manDur = 0.0;
        double startBurnIn = double.NaN;
        if (maneuver is not null && totalThrustN > 10.0)
        {
            hasMan = true;
            manDur = maneuver.EstimateBurnDurationSeconds(massKg, totalThrustN, effIsp);
            // Split-burn: start at T - burnDuration/2
            startBurnIn = (maneuver.BurnUt - currentUt) - 0.5 * manDur;
        }

        // Suicide Burn calculation when descending toward surface
        bool hasSuicide = false;
        double tImpact = double.NaN;
        double sbDur = 0.0;
        double sbStartIn = double.NaN;
        double sbDv = 0.0;

        Vector3d surfVel = vesselVel - body.GetRotatingFrameVelocity(vesselPos);
        Vector3d up = vesselPos.Normalized;
        double vVert = Vector3d.Dot(surfVel, up);

        if (!isLanded && altitudeAgl > 5.0 && altitudeAgl < 60_000.0 && vVert < -2.0 && totalThrustN > 10.0)
        {
            double g = body.GetGravityAcceleration(vesselPos).Length;
            double maxAccel = totalThrustN / massKg;
            if (maxAccel > g * 1.05)
            {
                // Kinematics: alt = |vVert|*t + 0.5*g*t^2  =>  tImpact
                double downSpd = -vVert;
                tImpact = (-downSpd + System.Math.Sqrt(downSpd * downSpd + 2.0 * g * altitudeAgl)) / System.Math.Max(0.01, g);
                double impactSpeed = System.Math.Sqrt(surfVel.LengthSquared + 2.0 * g * altitudeAgl);
                double netDecel = maxAccel - g;
                double stopDist = (impactSpeed * impactSpeed) / (2.0 * System.Math.Max(0.1, netDecel));
                sbDur = impactSpeed / System.Math.Max(0.1, netDecel);
                sbDv = impactSpeed;

                double remainingFreefallDist = System.Math.Max(0.0, altitudeAgl - stopDist);
                sbStartIn = remainingFreefallDist / System.Math.Max(1.0, downSpd + 0.5 * g * System.Math.Min(tImpact, 5.0));
                if (altitudeAgl <= stopDist)
                    sbStartIn = 0.0;
                hasSuicide = true;
            }
        }

        return new BurnGuidanceTelemetry(hasMan, manDur, startBurnIn, hasSuicide, tImpact, sbDur, sbStartIn, sbDv);
    }

    /// <summary>
    /// Transfer Window Planner equivalent: calculates Hohmann phase angle, wait time, and ejection/capture Δv
    /// from a circular parking orbit around a parent body to a target moon (e.g., Aurelia -> Selene or Mintaka).
    /// </summary>
    public static TransferWindowInfo ComputeMoonTransferWindow(
        CelestialBody parentBody,
        CelestialBody targetMoon,
        Vector3d vesselPosInParent,
        double currentUt)
    {
        double mu = parentBody.GravitationalParameter;
        double r1 = System.Math.Max(parentBody.RadiusMeters + 80_000.0, vesselPosInParent.Length);
        var (moonPos, moonVel) = targetMoon.GetRelativeStateAt(currentUt);
        double r2 = System.Math.Max(r1 + 100_000.0, moonPos.Length);

        // Hohmann transfer ellipse
        double aTrans = 0.5 * (r1 + r2);
        double tTrans = System.Math.PI * System.Math.Sqrt((aTrans * aTrans * aTrans) / mu);

        double vCirc1 = System.Math.Sqrt(mu / r1);
        double vTransPeri = System.Math.Sqrt(mu * (2.0 / r1 - 1.0 / aTrans));
        double ejectionDv = System.Math.Abs(vTransPeri - vCirc1);

        double vMoon = moonVel.Length;
        double vTransApo = System.Math.Sqrt(mu * (2.0 / r2 - 1.0 / aTrans));
        double vInf = System.Math.Abs(vMoon - vTransApo);
        double rMoonPark = targetMoon.RadiusMeters + 30_000.0;
        double vMoonPeri = System.Math.Sqrt(vInf * vInf + 2.0 * targetMoon.GravitationalParameter / rMoonPark);
        double vMoonCirc = System.Math.Sqrt(targetMoon.GravitationalParameter / rMoonPark);
        double captureDv = System.Math.Abs(vMoonPeri - vMoonCirc);

        // Optimal lead angle for moon at ejection: 180 deg - moonTravelDuringTransfer
        double nMoon = targetMoon.Orbit is { } mo ? mo.MeanMotion : System.Math.Sqrt(mu / (r2 * r2 * r2));
        double optimalLeadRad = System.Math.PI - nMoon * tTrans;
        optimalLeadRad = NormalizeAngleRad(optimalLeadRad);

        // Current phase angle (moon ahead of vessel in XZ orbital plane)
        double vesselAngle = System.Math.Atan2(vesselPosInParent.Z, vesselPosInParent.X);
        double moonAngle = System.Math.Atan2(moonPos.Z, moonPos.X);
        double currentLeadRad = NormalizeAngleRad(moonAngle - vesselAngle);

        double errRad = NormalizeAngleRad(currentLeadRad - optimalLeadRad);
        double nVessel = System.Math.Sqrt(mu / (r1 * r1 * r1));
        double synodicRate = System.Math.Abs(nVessel - nMoon);
        double waitSec = synodicRate > 1e-9 ? errRad / synodicRate : 0.0;
        if (errRad < 0.05 || (2.0 * System.Math.PI - errRad) < 0.05)
            waitSec = 0.0;

        return new TransferWindowInfo(
            TargetBodyId: targetMoon.Id,
            TargetBodyName: targetMoon.Name,
            CurrentPhaseAngleDeg: currentLeadRad * AstroConstants.RadToDeg,
            OptimalPhaseAngleDeg: optimalLeadRad * AstroConstants.RadToDeg,
            PhaseErrorDeg: System.Math.Min(errRad, 2.0 * System.Math.PI - errRad) * AstroConstants.RadToDeg,
            TimeToWindowSeconds: waitSec,
            EjectionDeltaVMs: ejectionDv,
            CaptureDeltaVMs: captureDv,
            TransferDurationSeconds: tTrans);
    }

    private static double NormalizeAngleRad(double a)
    {
        double twoPi = 2.0 * System.Math.PI;
        a %= twoPi;
        return a < 0.0 ? a + twoPi : a;
    }
}
