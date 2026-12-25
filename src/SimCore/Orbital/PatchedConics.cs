using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;

namespace Apogee.SimCore.Orbital;

public enum PatchTransitionType
{
    None,
    Impact,
    EscapeSoI,
    EncounterChild,
    Maneuver
}

public sealed record ConicPatch(
    string BodyId,
    KeplerElements Elements,
    double StartUt,
    double EndUt,
    PatchTransitionType EndTransition,
    string? NextBodyId = null,
    bool IsPostManeuver = false);

public readonly record struct ClosestApproachResult(
    bool Found,
    double Ut,
    double DistanceMeters,
    Vector3d VesselPosition,
    Vector3d TargetPosition);

/// <summary>
/// Multi-patch Patched Conics trajectory predictor with SoI escape, child moon/planet encounter root-finding,
/// surface impact detection, and Maneuver Node trajectory chaining.
/// </summary>
public static class PatchedConics
{
    /// <summary>
    /// Predicts forward patched conic segments starting from (startBodyId, relPos, relVel) at startUt,
    /// applying any future ManeuverNodes in chronological order.
    /// </summary>
    public static List<ConicPatch> PredictTrajectory(
        SolarSystem system,
        string startBodyId,
        Vector3d relPos,
        Vector3d relVel,
        double startUt,
        IReadOnlyList<ManeuverNode>? maneuvers = null,
        int maxPatches = 4)
    {
        var patches = new List<ConicPatch>(maxPatches);
        var pendingManeuvers = maneuvers is null
            ? new Queue<ManeuverNode>()
            : new Queue<ManeuverNode>(maneuvers.Where(m => m.BurnUt >= startUt).OrderBy(m => m.BurnUt));

        string currentBodyId = startBodyId;
        Vector3d curPos = relPos;
        Vector3d curVel = relVel;
        double curUt = startUt;
        bool postManeuver = false;

        for (int patchIndex = 0; patchIndex < maxPatches; patchIndex++)
        {
            CelestialBody body = system.GetBody(currentBodyId);
            KeplerElements orbit = OrbitSolver.FromStateVectors(curPos, curVel, body.GravitationalParameter, curUt);

            // Determine natural search horizon for this patch
            double horizonUt = orbit.IsElliptical
                ? curUt + orbit.OrbitalPeriod
                : curUt + EstimateHyperbolicHorizon(orbit, body.SphereOfInfluenceRadius);

            double earliestUt = double.PositiveInfinity;
            PatchTransitionType transition = PatchTransitionType.None;
            string? nextBodyId = null;

            // 1. Check upcoming maneuver node
            if (pendingManeuvers.Count > 0 && pendingManeuvers.Peek().BurnUt <= horizonUt)
            {
                earliestUt = pendingManeuvers.Peek().BurnUt;
                transition = PatchTransitionType.Maneuver;
            }

            // 2. Check planetary surface impact
            if (orbit.PeriapsisRadius < body.RadiusMeters &&
                OrbitSolver.TryGetTrueAnomalyAtRadius(orbit, body.RadiusMeters, out double impactNu))
            {
                // Inbound impact occurs at -impactNu (before periapsis)
                double tImpact = OrbitSolver.GetNextTimeAtTrueAnomaly(orbit, -impactNu, curUt + 1e-3);
                if (!double.IsNaN(tImpact) && tImpact > curUt && tImpact < earliestUt && tImpact <= horizonUt)
                {
                    earliestUt = tImpact;
                    transition = PatchTransitionType.Impact;
                    nextBodyId = null;
                }
            }

            // 3. Check SoI escape (for bodies with a parent and finite SoI)
            if (body.Parent is not null && double.IsFinite(body.SphereOfInfluenceRadius))
            {
                if ((orbit.IsHyperbolic || orbit.ApoapsisRadius > body.SphereOfInfluenceRadius) &&
                    OrbitSolver.TryGetTrueAnomalyAtRadius(orbit, body.SphereOfInfluenceRadius, out double escapeNu))
                {
                    // Outbound escape occurs at +escapeNu (after periapsis)
                    double tEscape = OrbitSolver.GetNextTimeAtTrueAnomaly(orbit, escapeNu, curUt + 1e-3);
                    if (!double.IsNaN(tEscape) && tEscape > curUt && tEscape < earliestUt)
                    {
                        earliestUt = tEscape;
                        transition = PatchTransitionType.EscapeSoI;
                        nextBodyId = body.Parent.Id;
                    }
                }
            }

            // 4. Check child body SoI encounters (e.g., Selene / Mintaka around Aurelia)
            double searchEnd = double.IsFinite(earliestUt) ? earliestUt : horizonUt;
            if (body.Children.Count > 0 && searchEnd > curUt + 1.0)
            {
                foreach (var child in body.Children)
                {
                    if (TryFindSoIEncounter(orbit, child, curUt, searchEnd, out double tEncounter))
                    {
                        if (tEncounter < earliestUt)
                        {
                            earliestUt = tEncounter;
                            transition = PatchTransitionType.EncounterChild;
                            nextBodyId = child.Id;
                            searchEnd = tEncounter;
                        }
                    }
                }
            }

            double patchEndUt = transition == PatchTransitionType.None
                ? (orbit.IsElliptical ? double.PositiveInfinity : horizonUt)
                : earliestUt;

            patches.Add(new ConicPatch(
                BodyId: currentBodyId,
                Elements: orbit,
                StartUt: curUt,
                EndUt: patchEndUt,
                EndTransition: transition,
                NextBodyId: nextBodyId,
                IsPostManeuver: postManeuver));

            if (transition == PatchTransitionType.None || transition == PatchTransitionType.Impact)
                break;

            if (transition == PatchTransitionType.Maneuver)
            {
                ManeuverNode node = pendingManeuvers.Dequeue();
                var (pAtBurn, vAtBurn) = OrbitSolver.ToStateVectors(orbit, node.BurnUt);
                curPos = pAtBurn;
                curVel = node.ApplyBurn(pAtBurn, vAtBurn);
                curUt = node.BurnUt;
                postManeuver = true;
                continue;
            }

            if (transition == PatchTransitionType.EscapeSoI && body.Parent is not null)
            {
                double tExit = earliestUt + 0.5; // Step slightly outside SoI to avoid immediate re-capture
                var (vPos, vVel) = OrbitSolver.ToStateVectors(orbit, tExit);
                var (bPos, bVel) = body.GetRelativeStateAt(tExit);
                currentBodyId = body.Parent.Id;
                curPos = bPos + vPos;
                curVel = bVel + vVel;
                curUt = tExit;
                continue;
            }

            if (transition == PatchTransitionType.EncounterChild && nextBodyId is not null)
            {
                CelestialBody child = system.GetBody(nextBodyId);
                double tEntry = earliestUt + 0.5; // Step cleanly inside child SoI
                var (vPos, vVel) = OrbitSolver.ToStateVectors(orbit, tEntry);
                var (cPos, cVel) = child.GetRelativeStateAt(tEntry);
                currentBodyId = child.Id;
                curPos = vPos - cPos;
                curVel = vVel - cVel;
                curUt = tEntry;
                continue;
            }

            break;
        }

        return patches;
    }

    /// <summary>
    /// Finds the closest approach between a vessel conic orbit and a sibling/child body orbiting the same parent.
    /// </summary>
    public static ClosestApproachResult FindClosestApproach(
        KeplerElements vesselOrbit,
        CelestialBody targetBody,
        double startUt,
        double endUt,
        int coarseSamples = 180)
    {
        if (endUt <= startUt)
            return new ClosestApproachResult(false, startUt, double.PositiveInfinity, Vector3d.Zero, Vector3d.Zero);

        double dt = (endUt - startUt) / coarseSamples;
        double bestT = startUt;
        double bestDistSq = double.PositiveInfinity;

        for (int i = 0; i <= coarseSamples; i++)
        {
            double t = startUt + i * dt;
            double dSq = DistanceSquaredAt(vesselOrbit, targetBody, t);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestT = t;
            }
        }

        // Golden-section search around best coarse bracket
        double a = System.Math.Max(startUt, bestT - dt);
        double b = System.Math.Min(endUt, bestT + dt);
        const double invPhi = 0.6180339887498949;

        double c = b - (b - a) * invPhi;
        double d = a + (b - a) * invPhi;
        double fc = DistanceSquaredAt(vesselOrbit, targetBody, c);
        double fd = DistanceSquaredAt(vesselOrbit, targetBody, d);

        for (int iter = 0; iter < 36; iter++)
        {
            if (fc < fd)
            {
                b = d;
                d = c;
                fd = fc;
                c = b - (b - a) * invPhi;
                fc = DistanceSquaredAt(vesselOrbit, targetBody, c);
            }
            else
            {
                a = c;
                c = d;
                fc = fd;
                d = a + (b - a) * invPhi;
                fd = DistanceSquaredAt(vesselOrbit, targetBody, d);
            }
        }

        double minT = 0.5 * (a + b);
        var (vPos, _) = OrbitSolver.ToStateVectors(vesselOrbit, minT);
        Vector3d tPos = targetBody.GetRelativePositionAt(minT);
        double minDist = Vector3d.Distance(vPos, tPos);
        return new ClosestApproachResult(true, minT, minDist, vPos, tPos);
    }

    private static bool TryFindSoIEncounter(
        KeplerElements vesselOrbit,
        CelestialBody child,
        double startUt,
        double endUt,
        out double entryUt)
    {
        entryUt = double.PositiveInfinity;
        if (child.Orbit is null || !double.IsFinite(child.SphereOfInfluenceRadius))
            return false;

        double soi = child.SphereOfInfluenceRadius;
        double childMinR = child.Orbit.Value.PeriapsisRadius - soi;
        double childMaxR = child.Orbit.Value.ApoapsisRadius + soi;

        // Fast radial overlap prune
        if (vesselOrbit.PeriapsisRadius > childMaxR)
            return false;
        if (vesselOrbit.IsElliptical && vesselOrbit.ApoapsisRadius < childMinR)
            return false;

        const int samples = 240;
        double dt = (endUt - startUt) / samples;
        double prevT = startUt;
        double prevDist = System.Math.Sqrt(DistanceSquaredAt(vesselOrbit, child, prevT));

        for (int i = 1; i <= samples; i++)
        {
            double t = startUt + i * dt;
            double dist = System.Math.Sqrt(DistanceSquaredAt(vesselOrbit, child, t));

            // Direct crossing into SoI
            if (prevDist > soi && dist <= soi)
            {
                entryUt = BisectSoIEntry(vesselOrbit, child, prevT, t, soi);
                return true;
            }

            // Check if minimum inside [prevT, t] dips inside SoI (grazing encounter)
            if (dist < soi * 2.5 || prevDist < soi * 2.5)
            {
                var ca = FindClosestApproach(vesselOrbit, child, prevT, t, 12);
                if (ca.Found && ca.DistanceMeters < soi && ca.Ut > startUt + 1.0)
                {
                    if (prevDist > soi)
                    {
                        entryUt = BisectSoIEntry(vesselOrbit, child, prevT, ca.Ut, soi);
                        return true;
                    }
                }
            }

            prevT = t;
            prevDist = dist;
        }

        return false;
    }

    private static double BisectSoIEntry(
        KeplerElements vesselOrbit,
        CelestialBody child,
        double outsideT,
        double insideT,
        double soi)
    {
        double lo = outsideT;
        double hi = insideT;
        for (int i = 0; i < 40; i++)
        {
            double mid = 0.5 * (lo + hi);
            double d = System.Math.Sqrt(DistanceSquaredAt(vesselOrbit, child, mid));
            if (d > soi)
                lo = mid;
            else
                hi = mid;
        }
        return hi;
    }

    private static double DistanceSquaredAt(KeplerElements vesselOrbit, CelestialBody child, double ut)
    {
        var (vPos, _) = OrbitSolver.ToStateVectors(vesselOrbit, ut);
        Vector3d cPos = child.GetRelativePositionAt(ut);
        return Vector3d.DistanceSquared(vPos, cPos);
    }

    private static double EstimateHyperbolicHorizon(KeplerElements orbit, double soiRadius)
    {
        if (double.IsFinite(soiRadius) && OrbitSolver.TryGetTrueAnomalyAtRadius(orbit, soiRadius, out double escNu))
        {
            double tEsc = OrbitSolver.GetNextTimeAtTrueAnomaly(orbit, escNu, orbit.Epoch);
            if (!double.IsNaN(tEsc) && tEsc > orbit.Epoch)
                return (tEsc - orbit.Epoch) * 1.1 + 600.0;
        }
        // Fallback horizon for star escape or unbounded hyperbola
        return 86400.0 * 30.0;
    }
}
