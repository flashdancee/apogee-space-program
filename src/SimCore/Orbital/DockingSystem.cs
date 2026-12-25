using Apogee.SimCore.Math;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Orbital;

public readonly record struct RendezvousTelemetry(
    bool HasTarget,
    string TargetName,
    Vector3d RelativePositionWorld,
    Vector3d RelativeVelocityWorld,
    double DistanceMeters,
    double ClosingSpeedMs,
    Vector3d TargetDirectionWorld,
    Vector3d RelativeProgradeWorld,
    Vector3d RelativeRetrogradeWorld,
    double PortAlignmentAngleDeg,
    bool PortsCompatible,
    bool WithinMagneticCapture,
    bool ReadyToHardDock,
    string? ActivePortId,
    string? TargetPortId);

/// <summary>
/// Evaluates orbital rendezvous relative vectors, port-to-port alignment, damped magnetic capture forces,
/// and hard-dock capture criteria between two spacecraft in the same Sphere of Influence.
/// </summary>
public static class DockingSystem
{
    public static RendezvousTelemetry Evaluate(
        VesselGraph activeVessel,
        Vector3d activePosWorld,
        Vector3d activeVelWorld,
        Quaterniond activeOriWorld,
        VesselGraph targetVessel,
        Vector3d targetPosWorld,
        Vector3d targetVelWorld,
        Quaterniond targetOriWorld)
    {
        Vector3d relPos = targetPosWorld - activePosWorld;
        Vector3d relVel = activeVelWorld - targetVelWorld; // Active velocity relative to target
        double dist = relPos.Length;
        Vector3d toTarget = dist > 1e-6 ? relPos / dist : Vector3d.UnitY;
        double closingSpeed = Vector3d.Dot(relVel, toTarget); // Positive = approaching target

        Vector3d relPro = relVel.Length > 0.05 ? relVel.Normalized : toTarget;
        Vector3d relRet = -relPro;

        // Find closest compatible free docking port pair
        var activePorts = activeVessel.Parts
            .Where(p => p.Definition.DockingPort is not null && !p.IsDockedConnection)
            .ToList();
        var targetPorts = targetVessel.Parts
            .Where(p => p.Definition.DockingPort is not null && !p.IsDockedConnection)
            .ToList();

        PartInstance? bestA = null;
        PartInstance? bestT = null;
        double bestPortDist = double.PositiveInfinity;
        double bestAlignDeg = 180.0;

        foreach (var ap in activePorts)
        {
            Vector3d aWorldPos = activePosWorld + activeOriWorld.Rotate(ap.LocalPosition);
            Vector3d aAxis = activeOriWorld.Rotate(ap.LocalRotation.Rotate(Vector3d.UnitY)).Normalized;

            foreach (var tp in targetPorts)
            {
                if (!string.Equals(ap.Definition.DockingPort!.PortSize, tp.Definition.DockingPort!.PortSize, StringComparison.OrdinalIgnoreCase))
                    continue;

                Vector3d tWorldPos = targetPosWorld + targetOriWorld.Rotate(tp.LocalPosition);
                Vector3d tAxis = targetOriWorld.Rotate(tp.LocalRotation.Rotate(Vector3d.UnitY)).Normalized;

                double pDist = Vector3d.Distance(aWorldPos, tWorldPos);
                if (pDist < bestPortDist)
                {
                    bestPortDist = pDist;
                    bestA = ap;
                    bestT = tp;
                    // Ports should face each other (aAxis ≈ -tAxis)
                    double dot = System.Math.Clamp(Vector3d.Dot(aAxis, -tAxis), -1.0, 1.0);
                    bestAlignDeg = System.Math.Acos(dot) * AstroConstants.RadToDeg;
                }
            }
        }

        bool portsCompatible = bestA is not null && bestT is not null;
        bool withinCapture = false;
        bool readyToDock = false;

        if (portsCompatible)
        {
            var spec = bestA!.Definition.DockingPort!;
            double relSpeed = relVel.Length;
            withinCapture = bestPortDist <= spec.CaptureRangeMeters
                         && bestAlignDeg <= spec.MaxAlignmentAngleDeg
                         && relSpeed <= spec.MaxCaptureSpeedMs;

            readyToDock = bestPortDist <= spec.HardDockDistanceMeters
                       && bestAlignDeg <= spec.MaxAlignmentAngleDeg * 0.85
                       && relSpeed <= System.Math.Min(1.2, spec.MaxCaptureSpeedMs);
        }

        return new RendezvousTelemetry(
            HasTarget: true,
            TargetName: targetVessel.Name,
            RelativePositionWorld: relPos,
            RelativeVelocityWorld: relVel,
            DistanceMeters: portsCompatible ? System.Math.Min(dist, bestPortDist) : dist,
            ClosingSpeedMs: closingSpeed,
            TargetDirectionWorld: toTarget,
            RelativeProgradeWorld: relPro,
            RelativeRetrogradeWorld: relRet,
            PortAlignmentAngleDeg: bestAlignDeg,
            PortsCompatible: portsCompatible,
            WithinMagneticCapture: withinCapture,
            ReadyToHardDock: readyToDock,
            ActivePortId: bestA?.InstanceId,
            TargetPortId: bestT?.InstanceId);
    }

    /// <summary>
    /// Computes damped magnetic docking capture attraction force (Newtons, world frame) when within capture range.
    /// </summary>
    public static Vector3d ComputeMagneticCaptureForce(RendezvousTelemetry telemetry, double magnetForceNewtons = 1400.0)
    {
        if (!telemetry.WithinMagneticCapture || telemetry.DistanceMeters < 1e-4)
            return Vector3d.Zero;

        // Smooth inverse-distance pull + relative velocity damping to guide ports together cleanly
        double pullScale = System.Math.Clamp(1.0 - telemetry.DistanceMeters / 4.0, 0.25, 1.0);
        Vector3d pull = telemetry.TargetDirectionWorld * (magnetForceNewtons * pullScale);
        Vector3d damp = -telemetry.RelativeVelocityWorld * (magnetForceNewtons * 0.45);
        return pull + damp;
    }
}
