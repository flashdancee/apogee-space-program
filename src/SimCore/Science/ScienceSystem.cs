using Apogee.SimCore.Celestial;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Science;

public enum FlightSituation
{
    Surface,
    FlyingLow,
    FlyingHigh,
    SpaceLow,
    SpaceHigh
}

public sealed record ScienceReport(
    string Key,
    string ExperimentId,
    string Title,
    string BodyId,
    string BodyName,
    FlightSituation Situation,
    double SciencePoints);

public sealed record MissionRecoverySummary(
    string VesselName,
    double MissionElapsedSeconds,
    double MaxAltitudeMeters,
    List<string> BodiesVisited,
    List<ScienceReport> ScienceReports,
    double TotalScienceEarned,
    bool LandedSafely);

/// <summary>
/// Evaluates flight situations and tracks science experiments and mission recovery totals.
/// </summary>
public sealed class ScienceLedger
{
    private readonly HashSet<string> _completedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ScienceReport> _reports = [];

    public IReadOnlyList<ScienceReport> Reports => _reports;
    public double TotalScience => _reports.Sum(r => r.SciencePoints);

    public static FlightSituation ClassifySituation(
        CelestialBody body,
        double altitudeAslMeters,
        double altitudeAglMeters,
        bool isLanded)
    {
        if (isLanded || altitudeAglMeters <= 25.0)
            return FlightSituation.Surface;

        if (body.Atmosphere.HasAtmosphere && altitudeAslMeters < body.Atmosphere.HeightMeters)
        {
            return altitudeAslMeters < body.Atmosphere.HeightMeters * 0.35
                ? FlightSituation.FlyingLow
                : FlightSituation.FlyingHigh;
        }

        return altitudeAslMeters < body.SpaceHighThresholdMeters
            ? FlightSituation.SpaceLow
            : FlightSituation.SpaceHigh;
    }

    public ScienceReport? CollectExperiment(
        string experimentId,
        string title,
        double baseValue,
        CelestialBody body,
        FlightSituation situation,
        VesselGraph vessel,
        bool requiresScienceBay)
    {
        if (requiresScienceBay && !vessel.HasScienceBay)
            return null;

        string key = $"{body.Id}:{situation}:{experimentId}";
        if (_completedKeys.Contains(key))
            return null;

        double bodyMult = situation switch
        {
            FlightSituation.Surface => body.ScienceMultiplierSurface,
            FlightSituation.FlyingLow => body.ScienceMultiplierSurface * 1.2,
            FlightSituation.FlyingHigh => body.ScienceMultiplierSpaceLow * 0.9,
            FlightSituation.SpaceLow => body.ScienceMultiplierSpaceLow,
            FlightSituation.SpaceHigh => body.ScienceMultiplierSpaceHigh,
            _ => 1.0
        };

        double pts = System.Math.Round(baseValue * bodyMult, 1);
        var report = new ScienceReport(key, experimentId, title, body.Id, body.Name, situation, pts);
        _completedKeys.Add(key);
        _reports.Add(report);
        return report;
    }
}
