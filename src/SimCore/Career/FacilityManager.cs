namespace Apogee.SimCore.Career;

public enum GameMode
{
    Career,
    Science,
    Sandbox
}

public enum FacilityType
{
    LaunchPad,
    Vab,
    MissionControl,
    ResearchAndDevelopment,
    TrackingStation,
    AstronautComplex
}

public sealed record FacilityLevelInfo(
    FacilityType Facility,
    int Level,
    string Title,
    string BenefitSummary,
    double UpgradeCostToNext);

/// <summary>
/// KSP-authentic upgradeable Space Center facilities (Levels 1 -> 3).
/// Enforces meaningful early-game engineering constraints (mass, part count, active contracts,
/// R&amp;D science cap, maneuver nodes, orbital EVA) that give players motivating reasons to earn Funds.
/// </summary>
public sealed class FacilityManager
{
    private readonly Dictionary<FacilityType, int> _levels = new()
    {
        [FacilityType.LaunchPad] = 1,
        [FacilityType.Vab] = 1,
        [FacilityType.MissionControl] = 1,
        [FacilityType.ResearchAndDevelopment] = 1,
        [FacilityType.TrackingStation] = 1,
        [FacilityType.AstronautComplex] = 1
    };

    public int GetLevel(FacilityType facility) => _levels.TryGetValue(facility, out int lvl) ? lvl : 1;

    public void SetLevel(FacilityType facility, int level) =>
        _levels[facility] = System.Math.Clamp(level, 1, 3);

    public void SetAllLevels(int level)
    {
        int clamped = System.Math.Clamp(level, 1, 3);
        foreach (var key in _levels.Keys.ToList())
            _levels[key] = clamped;
    }

    public Dictionary<FacilityType, int> ExportLevels() => new(_levels);

    public double GetUpgradeCost(FacilityType facility)
    {
        int cur = GetLevel(facility);
        if (cur >= 3) return 0.0;
        return (facility, cur) switch
        {
            (FacilityType.LaunchPad, 1) => 45_000.0,
            (FacilityType.LaunchPad, 2) => 180_000.0,
            (FacilityType.Vab, 1) => 60_000.0,
            (FacilityType.Vab, 2) => 220_000.0,
            (FacilityType.MissionControl, 1) => 30_000.0,
            (FacilityType.MissionControl, 2) => 120_000.0,
            (FacilityType.ResearchAndDevelopment, 1) => 90_000.0,
            (FacilityType.ResearchAndDevelopment, 2) => 300_000.0,
            (FacilityType.TrackingStation, 1) => 45_000.0,
            (FacilityType.TrackingStation, 2) => 150_000.0,
            (FacilityType.AstronautComplex, 1) => 35_000.0,
            (FacilityType.AstronautComplex, 2) => 125_000.0,
            _ => 0.0
        };
    }

    public bool TryUpgrade(FacilityType facility, ref double funds)
    {
        int cur = GetLevel(facility);
        if (cur >= 3) return false;
        double cost = GetUpgradeCost(facility);
        if (funds + 1e-6 < cost) return false;
        funds = System.Math.Max(0.0, funds - cost);
        _levels[facility] = cur + 1;
        return true;
    }

    // Effective gameplay limits (unrestricted in Sandbox/Science modes)
    public double GetMaxLaunchMassKg(GameMode mode) => mode != GameMode.Career ? double.PositiveInfinity : GetLevel(FacilityType.LaunchPad) switch
    {
        1 => 18_000.0,   // 18 tonnes (matches KSP Level 1 Launch Pad!)
        2 => 140_000.0,  // 140 tonnes
        _ => double.PositiveInfinity
    };

    public double GetMaxLaunchHeightMeters(GameMode mode) => mode != GameMode.Career ? double.PositiveInfinity : GetLevel(FacilityType.LaunchPad) switch
    {
        1 => 20.0,
        2 => 40.0,
        _ => double.PositiveInfinity
    };

    public int GetMaxPartCount(GameMode mode) => mode != GameMode.Career ? int.MaxValue : GetLevel(FacilityType.Vab) switch
    {
        1 => 30,         // 30 parts (matches KSP Level 1 VAB!)
        2 => 255,
        _ => int.MaxValue
    };

    public int GetMaxActiveContracts(GameMode mode) => mode != GameMode.Career ? int.MaxValue : GetLevel(FacilityType.MissionControl) switch
    {
        1 => 3,
        2 => 7,
        _ => int.MaxValue
    };

    public double GetMaxResearchNodeCost(GameMode mode) => mode != GameMode.Career ? double.PositiveInfinity : GetLevel(FacilityType.ResearchAndDevelopment) switch
    {
        1 => 100.0,      // Matches KSP Level 1 R&D cap (<100 Sci nodes)
        2 => 500.0,
        _ => double.PositiveInfinity
    };

    public bool CanTakeSurfaceSamples(GameMode mode) =>
        mode != GameMode.Career || GetLevel(FacilityType.ResearchAndDevelopment) >= 2;

    public bool CanUseManeuverNodes(GameMode mode) =>
        mode != GameMode.Career || GetLevel(FacilityType.TrackingStation) >= 2;

    public bool CanDoOrbitalEva(GameMode mode) =>
        mode != GameMode.Career || GetLevel(FacilityType.AstronautComplex) >= 2;

    public FacilityLevelInfo GetInfo(FacilityType facility)
    {
        int lvl = GetLevel(facility);
        string title = facility switch
        {
            FacilityType.LaunchPad => "Launch Pad & Runway",
            FacilityType.Vab => "Vehicle Assembly Building",
            FacilityType.MissionControl => "Mission Control",
            FacilityType.ResearchAndDevelopment => "Research & Development",
            FacilityType.TrackingStation => "Tracking Station",
            FacilityType.AstronautComplex => "Astronaut Complex",
            _ => facility.ToString()
        };

        string summary = (facility, lvl) switch
        {
            (FacilityType.LaunchPad, 1) => "Max Launch Mass: 18 t  •  Max Height: 20 m",
            (FacilityType.LaunchPad, 2) => "Max Launch Mass: 140 t  •  Max Height: 40 m",
            (FacilityType.LaunchPad, _) => "Unlimited Launch Mass & Height",

            (FacilityType.Vab, 1) => "Max Parts: 30",
            (FacilityType.Vab, 2) => "Max Parts: 255",
            (FacilityType.Vab, _) => "Unlimited Parts",

            (FacilityType.MissionControl, 1) => "Max Active Contracts: 3",
            (FacilityType.MissionControl, 2) => "Max Active Contracts: 7",
            (FacilityType.MissionControl, _) => "Unlimited Active Contracts",

            (FacilityType.ResearchAndDevelopment, 1) => "Research Cap: ≤ 100 Sci  •  Surface Samples Locked",
            (FacilityType.ResearchAndDevelopment, 2) => "Research Cap: ≤ 500 Sci  •  Surface Samples Unlocked",
            (FacilityType.ResearchAndDevelopment, _) => "Unlimited Tech Research  •  Surface Samples Unlocked",

            (FacilityType.TrackingStation, 1) => "Basic Orbit Line  •  Maneuver Planner Locked (Upgrade to L2)",
            (FacilityType.TrackingStation, 2) => "Patched Conics & Maneuver Nodes Unlocked",
            (FacilityType.TrackingStation, _) => "Deep-Space Multi-Patch Tracking Unlocked",

            (FacilityType.AstronautComplex, 1) => "Surface EVA on Aurelia  •  Orbital EVA Locked",
            (FacilityType.AstronautComplex, 2) => "Orbital EVA & Expedition Flags Unlocked",
            (FacilityType.AstronautComplex, _) => "Full Deep-Space EVA & Unlimited Crew",
            _ => ""
        };

        return new FacilityLevelInfo(facility, lvl, title, summary, GetUpgradeCost(facility));
    }
}
