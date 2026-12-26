using Apogee.SimCore.Career;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Control;

public enum AutopilotMode
{
    Off,
    AscentGuidance,
    ExecuteManeuverNode,
    CircularizeAtAp,
    SuicideBurnLanding
}

public readonly record struct AutopilotOutput(
    bool Active,
    Vector3d? TargetHeadingWorld,
    double? ThrottleOverride,
    bool RequestAutoStage,
    string StatusText);

/// <summary>
/// Career-gated MechJeb-inspired Flight Computer:
/// - Unlocks progressively via R&amp;D Tech Tree (Flight Control -> Maneuver Executor &amp; Circularize;
///   Orbital Rendezvous -> Ascent Guidance &amp; Auto-Landing) so players master manual flight first,
///   then automate routine orbital operations!
/// </summary>
public sealed class FlightComputer
{
    public AutopilotMode Mode { get; set; } = AutopilotMode.Off;
    public double TargetApoapsisMeters { get; set; } = 85_000.0;
    public double LaunchAzimuthDeg { get; set; } = 90.0; // Due East equatorial orbit

    public static bool IsModeUnlocked(AutopilotMode mode, TechTree techTree, GameMode gameMode)
    {
        if (gameMode == GameMode.Sandbox || mode == AutopilotMode.Off)
            return true;

        return mode switch
        {
            AutopilotMode.ExecuteManeuverNode or AutopilotMode.CircularizeAtAp =>
                techTree.IsNodeUnlocked("flight_control"),
            AutopilotMode.AscentGuidance or AutopilotMode.SuicideBurnLanding =>
                techTree.IsNodeUnlocked("orbital_rendezvous"),
            _ => true
        };
    }

    public static string GetRequiredTechName(AutopilotMode mode) => mode switch
    {
        AutopilotMode.ExecuteManeuverNode or AutopilotMode.CircularizeAtAp => "Flight Control (45 Sci)",
        AutopilotMode.AscentGuidance or AutopilotMode.SuicideBurnLanding => "Orbital Rendezvous (90 Sci)",
        _ => ""
    };

    /// <summary>
    /// Creates an exact analytical Circularize-at-Apoapsis Maneuver Node.
    /// </summary>
    public static ManeuverNode? CreateCircularizeAtApNode(KeplerElements orbit, CelestialBody body, double currentUt)
    {
        if (orbit.IsHyperbolic || !orbit.IsElliptical)
            return null;

        double tAp = OrbitSolver.GetNextTimeAtTrueAnomaly(orbit, System.Math.PI, currentUt + 5.0);
        if (double.IsNaN(tAp))
            return null;

        var (apPos, apVel) = OrbitSolver.ToStateVectors(orbit, tAp);
        double rAp = apPos.Length;
        double vCirc = System.Math.Sqrt(body.GravitationalParameter / rAp);
        double vCurr = apVel.Length;
        double dv = vCirc - vCurr;

        return new ManeuverNode
        {
            BurnUt = tAp,
            ProgradeDeltaV = dv
        };
    }

    public AutopilotOutput ComputeStep(
        CelestialBody body,
        Vector3d vesselPos,
        Vector3d vesselVel,
        Quaterniond vesselOrientation,
        KeplerElements currentOrbit,
        VesselGraph vessel,
        ManeuverNode? activeManeuver,
        BurnGuidanceTelemetry burnGuidance,
        double currentUt,
        bool isLanded)
    {
        if (Mode == AutopilotMode.Off)
            return new AutopilotOutput(false, null, null, false, "Flight Computer: Standby");

        var srfFrame = CelestialBody.GetLocalSurfaceFrame(vesselPos);
        double altAsl = body.GetAltitudeAboveSeaLevel(vesselPos);
        double apAlt = currentOrbit.ApoapsisAltitude(body.RadiusMeters);
        double peAlt = currentOrbit.PeriapsisAltitude(body.RadiusMeters);

        // Auto-stage helper: if an active liquid/SRB stage has run dry while we want thrust
        bool activeStageDry = vessel.Parts.Any(p => p.IsEngineActive) &&
            vessel.Parts.Where(p => p.IsEngineActive && p.Definition.Engine is not null)
                .All(p =>
                {
                    var eng = p.Definition.Engine!;
                    if (eng.PropellantType == "SolidFuel") return p.GetResource("SolidFuel") <= 0.1;
                    return vessel.Parts.Sum(x => x.GetResource("LiquidFuel")) <= 0.1;
                });

        switch (Mode)
        {
            case AutopilotMode.AscentGuidance:
            {
                double atmoH = body.Atmosphere.HasAtmosphere ? body.Atmosphere.HeightMeters : 25_000.0;
                double azRad = LaunchAzimuthDeg * AstroConstants.DegToRad;
                Vector3d eastHeading = (srfFrame.North * System.Math.Cos(azRad) + srfFrame.East * System.Math.Sin(azRad)).Normalized;

                // If circularized, complete!
                if (!currentOrbit.IsHyperbolic && peAlt >= atmoH + 2_000.0 && apAlt >= TargetApoapsisMeters * 0.95)
                {
                    Mode = AutopilotMode.Off;
                    return new AutopilotOutput(false, null, 0.0, false, "Ascent Guidance: Orbit Achieved!");
                }

                // Gravity turn pitch curve (90 deg vertical at 0m -> 0 deg horizontal at 75% atmo height)
                double turnFrac = System.Math.Clamp(altAsl / (atmoH * 0.78), 0.0, 1.0);
                double pitchRad = (1.0 - System.Math.Pow(turnFrac, 0.65)) * (System.Math.PI * 0.5);
                Vector3d desiredDir = (srfFrame.Up * System.Math.Sin(pitchRad) + eastHeading * System.Math.Cos(pitchRad)).Normalized;

                if (apAlt < TargetApoapsisMeters)
                {
                    double thr = apAlt > TargetApoapsisMeters * 0.94 ? 0.35 : 1.0;
                    return new AutopilotOutput(true, desiredDir, thr, activeStageDry,
                        $"MJ Ascent: Gravity Turn (Pitch {pitchRad * AstroConstants.RadToDeg:F0}° • Ap {apAlt / 1000.0:F1}/{TargetApoapsisMeters / 1000.0:F0} km)");
                }

                // Coasting to Apoapsis -> Circularize burn!
                double tAp = OrbitSolver.GetNextTimeAtTrueAnomaly(currentOrbit, System.Math.PI, currentUt);
                double dtAp = double.IsNaN(tAp) ? 999.0 : (tAp - currentUt);
                Vector3d prograde = vesselVel.Length > 1.0 ? vesselVel.Normalized : eastHeading;

                if (dtAp <= 22.0 && altAsl > atmoH * 0.85)
                {
                    return new AutopilotOutput(true, prograde, 1.0, activeStageDry,
                        $"MJ Ascent: Circularization Burn (Pe {peAlt / 1000.0:F1} km)");
                }
                return new AutopilotOutput(true, prograde, 0.0, false,
                    $"MJ Ascent: Coasting to Ap (T-{dtAp:F0}s)");
            }

            case AutopilotMode.ExecuteManeuverNode:
            case AutopilotMode.CircularizeAtAp:
            {
                if (activeManeuver is null)
                {
                    Mode = AutopilotMode.Off;
                    return new AutopilotOutput(false, null, 0.0, false, "MJ Node: No Maneuver Node");
                }

                Vector3d dvVec = activeManeuver.GetInertialDeltaV(vesselPos, vesselVel);
                double dvMag = dvVec.Length;
                if (dvMag < 0.8)
                {
                    Mode = AutopilotMode.Off;
                    return new AutopilotOutput(false, null, 0.0, false, "MJ Node: Burn Complete!");
                }

                Vector3d targetDir = dvVec.Normalized;
                Vector3d noseWorld = vesselOrientation.Rotate(Vector3d.UnitY).Normalized;
                double alignDeg = System.Math.Acos(System.Math.Clamp(Vector3d.Dot(noseWorld, targetDir), -1.0, 1.0)) * AstroConstants.RadToDeg;

                if (burnGuidance.HasManeuverGuidance && burnGuidance.StartBurnInSeconds > 1.5)
                {
                    return new AutopilotOutput(true, targetDir, 0.0, false,
                        $"MJ Node: Aligning ({alignDeg:F0}°) • Burn in T-{burnGuidance.StartBurnInSeconds:F0}s");
                }

                if (alignDeg > 18.0)
                {
                    return new AutopilotOutput(true, targetDir, 0.0, false,
                        $"MJ Node: Slewing to Burn Vector ({alignDeg:F0}° off)");
                }

                double throttle = dvMag < 15.0 ? System.Math.Clamp(dvMag / 15.0, 0.08, 1.0) : 1.0;
                return new AutopilotOutput(true, targetDir, throttle, activeStageDry,
                    $"MJ Node: Firing (Δv rem {dvMag:F1} m/s)");
            }

            case AutopilotMode.SuicideBurnLanding:
            {
                if (isLanded)
                {
                    Mode = AutopilotMode.Off;
                    return new AutopilotOutput(false, null, 0.0, false, "MJ Landing: Touchdown Confirmed!");
                }

                Vector3d surfVel = vesselVel - body.GetRotatingFrameVelocity(vesselPos);
                double spd = surfVel.Length;
                Vector3d retro = spd > 1.5 ? -surfVel.Normalized : srfFrame.Up;

                if (burnGuidance.HasSuicideBurnGuidance && burnGuidance.SuicideBurnStartInSeconds <= 1.2)
                {
                    double thr = spd < 12.0 ? System.Math.Clamp(spd / 12.0, 0.15, 1.0) : 1.0;
                    return new AutopilotOutput(true, retro, thr, activeStageDry,
                        $"MJ Landing: SUICIDE BURN (Spd {spd:F1} m/s)");
                }

                return new AutopilotOutput(true, retro, 0.0, false,
                    burnGuidance.HasSuicideBurnGuidance
                        ? $"MJ Landing: Holding Retrograde • Burn in T-{burnGuidance.SuicideBurnStartInSeconds:F1}s"
                        : "MJ Landing: Holding Retrograde");
            }
        }

        return new AutopilotOutput(false, null, null, false, "Flight Computer: Standby");
    }
}
