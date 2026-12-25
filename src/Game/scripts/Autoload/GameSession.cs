using System.Text.Json;
using Apogee.SimCore.Career;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Crew;
using Apogee.SimCore.Math;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Autoload;

public sealed record ScienceExperimentDef(
    string Id,
    string Title,
    double BaseValue,
    bool RequiresScienceBay,
    List<string> Situations);

public sealed record FlightQuickSave(
    double UniversalTime,
    double MissionElapsedTime,
    string BodyId,
    Vector3d RelativePosition,
    Vector3d RelativeVelocity,
    Quaterniond Orientation,
    VesselGraph VesselSnapshot,
    int NextStageToFire,
    double MaxAltitudeMeters);

/// <summary>
/// Global Autoload managing data-driven JSON registries (solar system, 27 parts, science,
/// TechTree, Contracts, CrewRoster), Sandbox vs. Career economy, craft persistence, and scene handoffs.
/// </summary>
public partial class GameSession : Node
{
    public static GameSession Instance { get; private set; } = null!;

    public SolarSystem SolarSystem { get; private set; } = null!;
    public PartRegistry PartRegistry { get; private set; } = null!;
    public TechTree TechTree { get; private set; } = null!;
    public ContractManager Contracts { get; private set; } = null!;
    public CrewRoster CrewRoster { get; } = new();
    public List<ScienceExperimentDef> ScienceExperiments { get; } = [];
    public ScienceLedger CareerScience { get; } = new();

    // Career / Sandbox Economy
    public bool IsSandboxMode { get; set; } = true;
    public double Funds { get; set; } = 50_000.0;
    public double SpendableScience { get; set; } = 20.0;
    public bool LaunchFromRunway { get; set; }

    public VesselGraph ActiveCraft { get; set; } = null!;
    public FlightQuickSave? QuickSave { get; set; }
    public MissionRecoverySummary? LastMissionSummary { get; set; }

    public string CraftsSaveDirectory => ProjectSettings.GlobalizePath("user://crafts");

    public override void _EnterTree()
    {
        Instance = this;
        LoadAllGameData();
    }

    public void LoadAllGameData()
    {
        // 1. Solar System
        string bodyPath = ProjectSettings.GlobalizePath("res://data/bodies/starter_system.json");
        SolarSystem = File.Exists(bodyPath)
            ? SolarSystem.LoadFromFile(bodyPath)
            : SolarSystem.CreateDefaultStarterSystem();

        // 2. Part Registry (loads all *.json packs under res://data/parts/)
        string partsDir = ProjectSettings.GlobalizePath("res://data/parts");
        PartRegistry = PartRegistry.LoadFromDirectory(partsDir);

        // 3. Tech Tree & Contracts
        string techPath = ProjectSettings.GlobalizePath("res://data/career/tech_tree.json");
        TechTree = File.Exists(techPath) ? TechTree.LoadFromFile(techPath) : new TechTree();

        string contractPath = ProjectSettings.GlobalizePath("res://data/career/contracts.json");
        Contracts = File.Exists(contractPath) ? ContractManager.LoadFromFile(contractPath) : new ContractManager();

        // 4. Science Experiments
        ScienceExperiments.Clear();
        string sciPath = ProjectSettings.GlobalizePath("res://data/science/experiments.json");
        if (File.Exists(sciPath))
        {
            var doc = JsonSerializer.Deserialize<SciencePackDto>(File.ReadAllText(sciPath), JsonOpts);
            if (doc?.Experiments is not null)
                ScienceExperiments.AddRange(doc.Experiments);
        }

        // 5. Default active craft
        if (ActiveCraft is null && PartRegistry.All.Count > 0)
            ActiveCraft = StarterCraftFactory.CreateOrbiter1(PartRegistry);

        EnsureStarterCraftPresetsSaved();
    }

    public void AwardCareerRewards(double funds, double science)
    {
        Funds += funds;
        SpendableScience += science;
    }

    public bool TryUnlockTechNode(string nodeId)
    {
        double sci = SpendableScience;
        if (!TechTree.TryUnlockNode(nodeId, ref sci))
            return false;
        SpendableScience = sci;
        return true;
    }

    public void EnsureStarterCraftPresetsSaved()
    {
        if (PartRegistry.All.Count == 0)
            return;

        try
        {
            Directory.CreateDirectory(CraftsSaveDirectory);
            SaveCraftIfMissing("hopper", StarterCraftFactory.CreateHopper(PartRegistry));
            SaveCraftIfMissing("orbiter_1", StarterCraftFactory.CreateOrbiter1(PartRegistry));
            SaveCraftIfMissing("selene_explorer", StarterCraftFactory.CreateLunarLander(PartRegistry));
            if (PartRegistry.TryGet("docking_port_jr", out _))
                SaveCraftIfMissing("gemini_docking", StarterCraftFactory.CreateOrbitalShuttle(PartRegistry));
            if (PartRegistry.TryGet("jet_whiplash", out _))
                SaveCraftIfMissing("aerodart_jet", StarterCraftFactory.CreateAeroDartJet(PartRegistry));
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Could not write starter crafts to user directory: {ex.Message}");
        }
    }

    private void SaveCraftIfMissing(string slug, VesselGraph craft)
    {
        string path = Path.Combine(CraftsSaveDirectory, $"{slug}.craft.json");
        if (!File.Exists(path))
            File.WriteAllText(path, craft.SerializeToJson());
    }

    public string SaveCraftToDisk(VesselGraph craft)
    {
        Directory.CreateDirectory(CraftsSaveDirectory);
        string safeName = string.Concat(craft.Name.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_')).Trim('_');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "craft";
        string path = Path.Combine(CraftsSaveDirectory, $"{safeName}.craft.json");
        File.WriteAllText(path, craft.SerializeToJson());
        return path;
    }

    public List<(string FileName, string FullPath)> ListSavedCrafts()
    {
        var results = new List<(string, string)>();
        if (!Directory.Exists(CraftsSaveDirectory))
            return results;

        foreach (string file in Directory.EnumerateFiles(CraftsSaveDirectory, "*.craft.json").OrderBy(f => f))
            results.Add((Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file)), file));
        return results;
    }

    public VesselGraph LoadCraftFromDisk(string path) =>
        VesselGraph.DeserializeFromJson(File.ReadAllText(path), PartRegistry);

    public void GoToMainMenu() => GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
    public void GoToVab(bool sphRunwayMode = false)
    {
        LaunchFromRunway = sphRunwayMode;
        GetTree().ChangeSceneToFile("res://scenes/VAB.tscn");
    }

    public void GoToMissionControl() => GetTree().ChangeSceneToFile("res://scenes/MissionControl.tscn");

    public void LaunchCraft(VesselGraph craft, bool? fromRunway = null)
    {
        ActiveCraft = craft.Clone();
        LaunchFromRunway = fromRunway ?? craft.IsSpaceplane;
        if (!IsSandboxMode)
            Funds = System.Math.Max(0.0, Funds - craft.TotalCostFunds);
        QuickSave = null;
        GetTree().ChangeSceneToFile("res://scenes/Flight.tscn");
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private sealed class SciencePackDto
    {
        public List<ScienceExperimentDef> Experiments { get; set; } = [];
    }
}
