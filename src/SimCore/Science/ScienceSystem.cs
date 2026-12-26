using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Science;

public enum FlightSituation
{
    SurfaceLanded,
    SurfaceSplashed,
    FlyingLow,
    FlyingHigh,
    SpaceLow,
    SpaceHigh
}

public sealed record ScienceArchiveEntry(
    string Key,
    string ExperimentId,
    string Title,
    string BodyId,
    string BodyName,
    string Biome,
    FlightSituation Situation,
    double ScienceEarned,
    double MaxPossibleScience);

public sealed record ScienceReport(
    string Key,
    string ExperimentId,
    string Title,
    string BodyId,
    string BodyName,
    string Biome,
    FlightSituation Situation,
    double SciencePoints,
    double MaxPossibleScience,
    double TransmissionEfficiency,
    bool WasTransmitted);

public sealed record MissionRecoverySummary(
    string VesselName,
    double MissionElapsedSeconds,
    double MaxAltitudeMeters,
    List<string> BodiesVisited,
    List<ScienceReport> ScienceReports,
    double VesselFlightRecoveryScience,
    double TotalScienceEarned,
    double VesselFundsRefunded,
    double RecoveryRefundFraction,
    double ReputationGained,
    bool LandedSafely);

/// <summary>
/// KSP-authentic Science System supporting:
/// - Biomes (LaunchPad, Shores, Ocean, Grasslands, Highlands, Midlands, Craters)
/// - Six KSP flight situations (SurfaceLanded, SurfaceSplashed, FlyingLow, FlyingHigh, SpaceLow, SpaceHigh)
/// - Pending stored data vs. partial-efficiency Antenna Transmission vs. 100% Craft Recovery
/// - Diminishing repeat science returns up to MaxValue tracked in the persistent Science Archive
/// - Craft Flight Recovery Science bonus (Atmospheric, Suborbital, Orbital, Lunar Return)
/// </summary>
public sealed class ScienceLedger
{
    private readonly Dictionary<string, ScienceArchiveEntry> _archive = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ScienceReport> _reports = [];

    public IReadOnlyList<ScienceReport> Reports => _reports;
    public IReadOnlyCollection<ScienceArchiveEntry> ArchiveEntries => _archive.Values;
    public double TotalScience => _archive.Values.Sum(e => e.ScienceEarned);

    public void RestoreArchive(IEnumerable<ScienceArchiveEntry> entries)
    {
        _archive.Clear();
        foreach (var e in entries)
            _archive[e.Key] = e;
    }

    public static FlightSituation ClassifySituation(
        CelestialBody body,
        double altitudeAslMeters,
        double altitudeAglMeters,
        bool isLanded)
    {
        if (isLanded || altitudeAglMeters <= 25.0)
        {
            if (body.HasOcean && altitudeAslMeters <= 3.0)
                return FlightSituation.SurfaceSplashed;
            return FlightSituation.SurfaceLanded;
        }

        if (body.Atmosphere.HasAtmosphere && altitudeAslMeters < body.Atmosphere.HeightMeters)
        {
            return altitudeAslMeters < body.Atmosphere.HeightMeters * 0.28
                ? FlightSituation.FlyingLow
                : FlightSituation.FlyingHigh;
        }

        return altitudeAslMeters < body.SpaceHighThresholdMeters
            ? FlightSituation.SpaceLow
            : FlightSituation.SpaceHigh;
    }

    public static string ClassifyBiome(CelestialBody body, Vector3d relativePosInertial, double ut)
    {
        Vector3d bodyFixedDir = body.RotateToBodyFixed(relativePosInertial.Normalized, ut);
        if (body.IsHomeworld)
        {
            double dotPad = Vector3d.Dot(bodyFixedDir, Vector3d.UnitX);
            if (dotPad > 0.99992) return "LaunchPad";
            if (dotPad > 0.9994) return "Shores";
        }

        double h = body.SampleTerrainHeightMeters(bodyFixedDir);
        if (body.HasOcean)
        {
            if (h <= 1.0) return "Ocean";
            if (h < body.TerrainHeightScaleMeters * 0.45) return "Grasslands";
            return "Highlands";
        }

        return h < body.TerrainHeightScaleMeters * 0.42 ? "Craters" : "Highlands";
    }

    public static double GetBodySituationMultiplier(CelestialBody body, FlightSituation situation) => situation switch
    {
        FlightSituation.SurfaceLanded => body.ScienceMultiplierSurface,
        FlightSituation.SurfaceSplashed => body.ScienceMultiplierSurface * 1.25,
        FlightSituation.FlyingLow => body.IsHomeworld ? 0.7 : body.ScienceMultiplierSurface * 1.2,
        FlightSituation.FlyingHigh => body.IsHomeworld ? 0.9 : body.ScienceMultiplierSpaceLow * 0.9,
        FlightSituation.SpaceLow => body.ScienceMultiplierSpaceLow,
        FlightSituation.SpaceHigh => body.ScienceMultiplierSpaceHigh,
        _ => 1.0
    };

    /// <summary>
    /// Computes how much Science a new experiment would yield right now (full recovery vs. transmitted).
    /// </summary>
    public ScienceReport? PreviewExperiment(
        string experimentId,
        string title,
        double baseValue,
        double maxValue,
        double transmissionEfficiency,
        CelestialBody body,
        string biome,
        FlightSituation situation,
        bool biomeDependent,
        bool transmit)
    {
        string effectiveBiome = biomeDependent ? biome : "Global";
        string key = $"{body.Id}:{situation}:{effectiveBiome}:{experimentId}";
        double mult = GetBodySituationMultiplier(body, situation);
        double maxTotal = System.Math.Round(System.Math.Max(baseValue, maxValue) * mult, 1);

        double alreadyEarned = _archive.TryGetValue(key, out var existing) ? existing.ScienceEarned : 0.0;
        double remaining = System.Math.Max(0.0, maxTotal - alreadyEarned);
        if (remaining < 0.1)
            return null;

        double firstPassFraction = maxValue > 0.0 ? System.Math.Clamp(baseValue / maxValue, 0.25, 1.0) : 1.0;
        double rawGain = remaining * firstPassFraction;
        double effectiveGain = transmit
            ? System.Math.Min(remaining, maxTotal * System.Math.Clamp(transmissionEfficiency, 0.1, 1.0) - alreadyEarned)
            : rawGain;

        effectiveGain = System.Math.Round(System.Math.Max(0.0, effectiveGain), 1);
        if (effectiveGain < 0.1)
            return null;

        return new ScienceReport(
            Key: key,
            ExperimentId: experimentId,
            Title: title,
            BodyId: body.Id,
            BodyName: body.Name,
            Biome: effectiveBiome,
            Situation: situation,
            SciencePoints: effectiveGain,
            MaxPossibleScience: maxTotal,
            TransmissionEfficiency: transmissionEfficiency,
            WasTransmitted: transmit);
    }

    /// <summary>
    /// Commits a previewed/collected report (either via antenna transmission or safe vessel recovery) to the Science Archive.
    /// </summary>
    public ScienceReport? CommitReport(ScienceReport report)
    {
        double already = _archive.TryGetValue(report.Key, out var existing) ? existing.ScienceEarned : 0.0;
        double remaining = System.Math.Max(0.0, report.MaxPossibleScience - already);
        double awarded = System.Math.Round(System.Math.Min(remaining, report.SciencePoints), 1);
        if (awarded < 0.1)
            return null;

        var finalized = report with { SciencePoints = awarded };
        _archive[report.Key] = new ScienceArchiveEntry(
            Key: report.Key,
            ExperimentId: report.ExperimentId,
            Title: report.Title,
            BodyId: report.BodyId,
            BodyName: report.BodyName,
            Biome: report.Biome,
            Situation: report.Situation,
            ScienceEarned: System.Math.Round(already + awarded, 1),
            MaxPossibleScience: report.MaxPossibleScience);
        _reports.Add(finalized);
        return finalized;
    }

    /// <summary>
    /// Convenience method preserving backwards compatibility with earlier unit tests.
    /// </summary>
    public ScienceReport? CollectExperiment(
        string experimentId,
        string title,
        double baseValue,
        CelestialBody body,
        FlightSituation situation,
        VesselGraph vessel,
        bool requiresScienceBay,
        string biome = "Global",
        double transmissionEfficiency = 1.0,
        bool transmit = false)
    {
        if (requiresScienceBay && !vessel.HasScienceBay)
            return null;

        var preview = PreviewExperiment(
            experimentId, title, baseValue, baseValue, transmissionEfficiency,
            body, biome, situation, biomeDependent: biome != "Global", transmit: transmit);
        return preview is null ? null : CommitReport(preview);
    }

    /// <summary>
    /// KSP Craft Recovery Science bonus: recovering a ship that flew in atmosphere, reached space,
    /// achieved orbit, or visited Selene/Mintaka awards one-time historical recovery science.
    /// </summary>
    public double AwardVesselRecoveryBonus(double maxAltitudeMeters, bool achievedOrbit, IReadOnlySet<string> bodiesVisited)
    {
        string key;
        string title;
        double pts;

        if (bodiesVisited.Contains("Mintaka"))
        {
            key = "recovery:mintaka"; title = "Recovery of a Vessel Returned from Mintaka"; pts = 30.0;
        }
        else if (bodiesVisited.Contains("Selene"))
        {
            key = "recovery:selene"; title = "Recovery of a Vessel Returned from Selene"; pts = 24.0;
        }
        else if (achievedOrbit)
        {
            key = "recovery:aurelia_orbit"; title = "Recovery of a Vessel Returned from Aurelia Orbit"; pts = 10.0;
        }
        else if (maxAltitudeMeters >= 70_000.0)
        {
            key = "recovery:aurelia_suborbital"; title = "Recovery of a Vessel Returned from Suborbital Space"; pts = 8.0;
        }
        else if (maxAltitudeMeters >= 500.0)
        {
            key = "recovery:aurelia_flight"; title = "Recovery of a Vessel After Atmospheric Flight"; pts = 5.0;
        }
        else
        {
            return 0.0;
        }

        var bonusReport = new ScienceReport(
            key, "vessel_recovery", title, "aurelia", "Aurelia", "Global",
            FlightSituation.SurfaceLanded, pts, pts, 1.0, false);
        var committed = CommitReport(bonusReport);
        return committed?.SciencePoints ?? 0.0;
    }

    /// <summary>
    /// Computes KSP-style vessel recovery funds refund fraction: 98% right at Space Center tapering down to 50% on far side of planet.
    /// </summary>
    public static double ComputeRecoveryRefundFraction(double distanceFromSpaceCenterMeters, double bodyRadiusMeters)
    {
        double maxSurfaceDist = System.Math.PI * System.Math.Max(1.0, bodyRadiusMeters);
        double ratio = System.Math.Clamp(distanceFromSpaceCenterMeters / maxSurfaceDist, 0.0, 1.0);
        return System.Math.Clamp(0.98 - 0.48 * ratio, 0.50, 0.98);
    }
}
