using System.Text.Json;
using Apogee.SimCore.Celestial;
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
/// Global Autoload managing data-driven JSON registries (solar system, parts, science),
/// active spacecraft handoff between VAB and Flight scenes, craft persistence, and QuickSave/QuickLoad.
/// </summary>
public partial class GameSession : Node
{
    public static GameSession Instance { get; private set; } = null!;

    public SolarSystem SolarSystem { get; private set; } = null!;
    public PartRegistry PartRegistry { get; private set; } = null!;
    public List<ScienceExperimentDef> ScienceExperiments { get; } = [];
    public ScienceLedger CareerScience { get; } = new();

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

        // 2. Part Registry
        string partsDir = ProjectSettings.GlobalizePath("res://data/parts");
        PartRegistry = PartRegistry.LoadFromDirectory(partsDir);

        // 3. Science Experiments
        ScienceExperiments.Clear();
        string sciPath = ProjectSettings.GlobalizePath("res://data/science/experiments.json");
        if (File.Exists(sciPath))
        {
            var doc = JsonSerializer.Deserialize<SciencePackDto>(File.ReadAllText(sciPath), JsonOpts);
            if (doc?.Experiments is not null)
                ScienceExperiments.AddRange(doc.Experiments);
        }

        // 4. Default active craft if none set
        if (ActiveCraft is null && PartRegistry.All.Count > 0)
            ActiveCraft = StarterCraftFactory.CreateOrbiter1(PartRegistry);

        EnsureStarterCraftPresetsSaved();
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
    public void GoToVab() => GetTree().ChangeSceneToFile("res://scenes/VAB.tscn");

    public void LaunchCraft(VesselGraph craft)
    {
        ActiveCraft = craft.Clone();
        QuickSave = null;
        GetTree().ChangeSceneToFile("res://scenes/Flight.tscn");
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private sealed class SciencePackDto
    {
        public List<ScienceExperimentDef> Experiments { get; set; } = [];
    }
}
