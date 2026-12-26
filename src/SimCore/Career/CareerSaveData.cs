using System.Text.Json;
using Apogee.SimCore.Crew;
using Apogee.SimCore.Math;
using Apogee.SimCore.Science;

namespace Apogee.SimCore.Career;

/// <summary>
/// Serializable persistent Career / Science / Sandbox profile saved to JSON on disk.
/// Preserves Funds, Spendable Science, Reputation (0..1000 = 0..100%), Facility Levels,
/// Unlocked Tech Nodes, Active/Completed Contracts, World-Firsts, Science Archives, and Planted Flags.
/// </summary>
public sealed class CareerSaveData
{
    public int SchemaVersion { get; set; } = 1;
    public string ProgramName { get; set; } = "Apogee Space Program";
    public GameMode Mode { get; set; } = GameMode.Career;
    public double Funds { get; set; } = 25_000.0;
    public double SpendableScience { get; set; } = 0.0;
    public double Reputation { get; set; } = 0.0; // 0..1000 scale (displayed as 0..100%)
    public Dictionary<FacilityType, int> FacilityLevels { get; set; } = [];
    public List<string> UnlockedTechNodes { get; set; } = [];
    public List<string> AcceptedContracts { get; set; } = [];
    public List<string> CompletedContracts { get; set; } = [];
    public string? ActiveStrategyId { get; set; }
    public List<string> AchievedWorldFirsts { get; set; } = [];
    public List<ScienceArchiveEntry> ScienceArchive { get; set; } = [];
    public Dictionary<string, string> ScanSatBitmasks { get; set; } = [];
    public List<MissionAlarm> Alarms { get; set; } = [];
    public List<SavedAstronautDto> CrewRecords { get; set; } = [];
    public List<SavedFlagDto> PlantedFlags { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    public static CareerSaveData FromJson(string json) =>
        JsonSerializer.Deserialize<CareerSaveData>(json, JsonOpts)
        ?? new CareerSaveData();

    /// <summary>
    /// Adds Reputation with KSP-style asymptotic diminishing curve approaching 1000 (100%).
    /// </summary>
    public static double ApplyReputationGain(double currentRep, double rawGain)
    {
        if (rawGain <= 0.0)
            return System.Math.Max(0.0, currentRep + rawGain);
        double headroom = System.Math.Clamp(1.0 - currentRep / 1000.0, 0.05, 1.0);
        return System.Math.Clamp(currentRep + rawGain * headroom, 0.0, 1000.0);
    }

    public static double ReputationPercent(double rep) => System.Math.Clamp(rep / 10.0, 0.0, 100.0);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public sealed class SavedAstronautDto
    {
        public string Id { get; set; } = "";
        public int ExperienceLevel { get; set; } = 1;
        public int MissionsFlown { get; set; }
        public double TotalFlightSeconds { get; set; }
        public int EvaCount { get; set; }
        public double MaxGLoadSurvived { get; set; }
        public List<AstronautRibbon> Ribbons { get; set; } = [];

        public static SavedAstronautDto FromAstronaut(Astronaut a) => new()
        {
            Id = a.Id,
            ExperienceLevel = a.ExperienceLevel,
            MissionsFlown = a.MissionsFlown,
            TotalFlightSeconds = a.TotalFlightSeconds,
            EvaCount = a.EvaCount,
            MaxGLoadSurvived = a.MaxGLoadSurvived,
            Ribbons = a.Ribbons.ToList()
        };
    }

    public sealed class SavedFlagDto
    {
        public string Id { get; set; } = "";
        public string BodyId { get; set; } = "";
        public string BodyName { get; set; } = "";
        public double[] Dir { get; set; } = [1, 0, 0];
        public string PlaqueTitle { get; set; } = "";
        public string PlaqueText { get; set; } = "";
        public string AstronautName { get; set; } = "";
        public double PlantedUt { get; set; }

        public static SavedFlagDto FromFlag(PlantedFlag f) => new()
        {
            Id = f.Id,
            BodyId = f.BodyId,
            BodyName = f.BodyName,
            Dir = [f.BodyFixedDirection.X, f.BodyFixedDirection.Y, f.BodyFixedDirection.Z],
            PlaqueTitle = f.PlaqueTitle,
            PlaqueText = f.PlaqueText,
            AstronautName = f.AstronautName,
            PlantedUt = f.PlantedUt
        };

        public PlantedFlag ToFlag() => new(
            Id, BodyId, BodyName,
            Dir.Length >= 3 ? new Vector3d(Dir[0], Dir[1], Dir[2]).Normalized : Vector3d.UnitX,
            PlaqueTitle, PlaqueText, AstronautName, PlantedUt);
    }
}
