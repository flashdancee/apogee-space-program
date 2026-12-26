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
    double MaxValue,
    double TransmissionEfficiency,
    bool BiomeDependent,
    bool RequiresCrew,
    bool RequiresEva,
    bool RequiresSurfaceSampleUnlock,
    string? RequiredPartId,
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
/// Global Autoload managing data-driven JSON registries (solar system, 32 parts, 7 science experiments,
/// 11-node TechTree, Storyline + Procedural Contracts, WorldFirsts, 6 Upgradeable Facilities, CrewRoster),
/// Career / Science / Sandbox modes, and automatic disk persistence to user://career_save.json.
/// </summary>
public partial class GameSession : Node
{
    public static GameSession Instance { get; private set; } = null!;

    public SolarSystem SolarSystem { get; private set; } = null!;
    public PartRegistry PartRegistry { get; private set; } = null!;
    public TechTree TechTree { get; private set; } = null!;
    public ContractManager Contracts { get; private set; } = null!;
    public FacilityManager Facilities { get; } = new();
    public WorldFirstsTracker WorldFirsts { get; } = new();
    public StrategyManager Strategies { get; } = new();
    public ScanSatMapper ScanSat { get; } = new();
    public AlarmClockManager Alarms { get; } = new();
    public CrewRoster CrewRoster { get; } = new();
    public List<ScienceExperimentDef> ScienceExperiments { get; } = [];
    public ScienceLedger CareerScience { get; } = new();

    // Career / Science / Sandbox Profile State
    public GameMode Mode { get; set; } = GameMode.Career;
    public bool IsSandboxMode
    {
        get => Mode == GameMode.Sandbox;
        set => Mode = value ? GameMode.Sandbox : GameMode.Career;
    }

    public double Funds { get; set; } = 25_000.0;
    public double SpendableScience { get; set; } = 0.0;
    public double Reputation { get; set; } = 0.0; // 0..1000 (0..100%)
    public bool LaunchFromRunway { get; set; }

    public VesselGraph ActiveCraft { get; set; } = null!;
    public FlightQuickSave? QuickSave { get; set; }
    public MissionRecoverySummary? LastMissionSummary { get; set; }

    public string CraftsSaveDirectory => ProjectSettings.GlobalizePath("user://crafts");
    public string SubassembliesSaveDirectory => ProjectSettings.GlobalizePath("user://subassemblies");
    public string CareerSaveFilePath => ProjectSettings.GlobalizePath("user://career_save.json");
    public bool HasSavedCareer => File.Exists(CareerSaveFilePath);

    public override void _EnterTree()
    {
        Instance = this;
        LoadAllGameData();
        if (HasSavedCareer)
            LoadCareerFromDisk();
        else
            StartNewGame(GameMode.Career, saveImmediately: false);
    }

    public void LoadAllGameData()
    {
        string bodyPath = ProjectSettings.GlobalizePath("res://data/bodies/starter_system.json");
        SolarSystem = File.Exists(bodyPath)
            ? SolarSystem.LoadFromFile(bodyPath)
            : SolarSystem.CreateDefaultStarterSystem();

        string partsDir = ProjectSettings.GlobalizePath("res://data/parts");
        PartRegistry = PartRegistry.LoadFromDirectory(partsDir);

        string techPath = ProjectSettings.GlobalizePath("res://data/career/tech_tree.json");
        TechTree = File.Exists(techPath) ? TechTree.LoadFromFile(techPath) : new TechTree();

        string contractPath = ProjectSettings.GlobalizePath("res://data/career/contracts.json");
        Contracts = File.Exists(contractPath) ? ContractManager.LoadFromFile(contractPath) : new ContractManager();

        ScienceExperiments.Clear();
        string sciPath = ProjectSettings.GlobalizePath("res://data/science/experiments.json");
        if (File.Exists(sciPath))
        {
            var doc = JsonSerializer.Deserialize<SciencePackDto>(File.ReadAllText(sciPath), JsonOpts);
            if (doc?.Experiments is not null)
                ScienceExperiments.AddRange(doc.Experiments);
        }

        if (ActiveCraft is null && PartRegistry.All.Count > 0)
            ActiveCraft = StarterCraftFactory.CreateFleaStarter(PartRegistry);

        EnsureStarterCraftPresetsSaved();
    }

    /// <summary>
    /// Resets progression and starts a fresh Career, Science, or Sandbox space program.
    /// </summary>
    public void StartNewGame(GameMode mode, bool saveImmediately = true)
    {
        Mode = mode;
        LastMissionSummary = null;
        QuickSave = null;
        LaunchFromRunway = false;

        string techPath = ProjectSettings.GlobalizePath("res://data/career/tech_tree.json");
        TechTree = File.Exists(techPath) ? TechTree.LoadFromFile(techPath) : new TechTree();

        string contractPath = ProjectSettings.GlobalizePath("res://data/career/contracts.json");
        Contracts = File.Exists(contractPath) ? ContractManager.LoadFromFile(contractPath) : new ContractManager();

        WorldFirsts.RestoreAchieved([]);
        Strategies.ClearStrategy();
        ScanSat.RestoreBitmasks(null, SolarSystem);
        Alarms.RestoreAlarms([]);
        CareerScience.RestoreArchive([]);
        CrewRoster.PlantedFlags.Clear();
        foreach (var a in CrewRoster.Crew)
        {
            a.MissionsFlown = 0;
            a.TotalFlightSeconds = 0.0;
            a.EvaCount = 0;
            a.MaxGLoadSurvived = 0.0;
            a.Ribbons.Clear();
        }

        if (mode == GameMode.Career)
        {
            Funds = 25_000.0;
            SpendableScience = 0.0;
            Reputation = 0.0;
            Facilities.SetAllLevels(1);
            if (PartRegistry.All.Count > 0)
                ActiveCraft = StarterCraftFactory.CreateFleaStarter(PartRegistry);
        }
        else if (mode == GameMode.Science)
        {
            Funds = 9_999_999.0;
            SpendableScience = 0.0;
            Reputation = 0.0;
            Facilities.SetAllLevels(3);
            if (PartRegistry.All.Count > 0)
                ActiveCraft = StarterCraftFactory.CreateFleaStarter(PartRegistry);
        }
        else
        {
            Funds = 9_999_999.0;
            SpendableScience = 9_999.0;
            Reputation = 1000.0;
            Facilities.SetAllLevels(3);
            if (PartRegistry.All.Count > 0)
                ActiveCraft = StarterCraftFactory.CreateOrbiter1(PartRegistry);
        }

        if (saveImmediately)
            SaveCareerToDisk();
    }

    public void SaveCareerToDisk()
    {
        try
        {
            var data = new CareerSaveData
            {
                Mode = Mode,
                Funds = Funds,
                SpendableScience = SpendableScience,
                Reputation = Reputation,
                FacilityLevels = Facilities.ExportLevels(),
                UnlockedTechNodes = TechTree.UnlockedNodeIds.ToList(),
                AcceptedContracts = Contracts.AcceptedIds.ToList(),
                CompletedContracts = Contracts.CompletedIds.ToList(),
                ActiveStrategyId = Strategies.ActiveStrategyId,
                AchievedWorldFirsts = WorldFirsts.AchievedIds.ToList(),
                ScienceArchive = CareerScience.ArchiveEntries.ToList(),
                ScanSatBitmasks = ScanSat.ExportBitmasks(),
                Alarms = Alarms.Alarms.ToList(),
                CrewRecords = CrewRoster.Crew.Select(CareerSaveData.SavedAstronautDto.FromAstronaut).ToList(),
                PlantedFlags = CrewRoster.PlantedFlags.Select(CareerSaveData.SavedFlagDto.FromFlag).ToList()
            };
            File.WriteAllText(CareerSaveFilePath, data.ToJson());
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Could not save career state: {ex.Message}");
        }
    }

    public bool LoadCareerFromDisk()
    {
        if (!File.Exists(CareerSaveFilePath))
            return false;

        try
        {
            var data = CareerSaveData.FromJson(File.ReadAllText(CareerSaveFilePath));
            Mode = data.Mode;
            Funds = data.Funds;
            SpendableScience = data.SpendableScience;
            Reputation = data.Reputation;

            foreach (var (fac, lvl) in data.FacilityLevels)
                Facilities.SetLevel(fac, lvl);

            TechTree.RestoreUnlockedNodes(data.UnlockedTechNodes);
            Contracts.RestoreState(data.AcceptedContracts, data.CompletedContracts, Reputation);
            Strategies.RestoreActiveStrategy(data.ActiveStrategyId);
            WorldFirsts.RestoreAchieved(data.AchievedWorldFirsts);
            CareerScience.RestoreArchive(data.ScienceArchive);
            ScanSat.RestoreBitmasks(data.ScanSatBitmasks, SolarSystem);
            Alarms.RestoreAlarms(data.Alarms);

            foreach (var savedCrew in data.CrewRecords)
            {
                var crew = CrewRoster.Crew.FirstOrDefault(c => string.Equals(c.Id, savedCrew.Id, StringComparison.OrdinalIgnoreCase));
                if (crew is null) continue;
                crew.ExperienceLevel = savedCrew.ExperienceLevel;
                crew.MissionsFlown = savedCrew.MissionsFlown;
                crew.TotalFlightSeconds = savedCrew.TotalFlightSeconds;
                crew.EvaCount = savedCrew.EvaCount;
                crew.MaxGLoadSurvived = savedCrew.MaxGLoadSurvived;
                crew.Ribbons.Clear();
                crew.Ribbons.AddRange(savedCrew.Ribbons);
            }

            CrewRoster.PlantedFlags.Clear();
            foreach (var f in data.PlantedFlags)
                CrewRoster.PlantedFlags.Add(f.ToFlag());

            if (Mode == GameMode.Career && PartRegistry.All.Count > 0)
                ActiveCraft = StarterCraftFactory.CreateFleaStarter(PartRegistry);

            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Could not load career state: {ex.Message}");
            return false;
        }
    }

    public void AwardCareerRewards(double funds, double science, double reputationGain = 0.0)
    {
        Funds += funds;
        SpendableScience += science;
        if (reputationGain != 0.0)
        {
            double scaledRep = reputationGain > 0.0 ? reputationGain * Strategies.ReputationGainMultiplier : reputationGain;
            Reputation = CareerSaveData.ApplyReputationGain(Reputation, scaledRep);
        }
        SaveCareerToDisk();
    }

    public bool TryActivateStrategy(string strategyId)
    {
        double f = Funds;
        if (!Strategies.TryActivateStrategy(strategyId, ref f, Mode))
            return false;
        Funds = f;
        SaveCareerToDisk();
        return true;
    }

    public double GetEffectiveCraftCost(VesselGraph craft) =>
        System.Math.Round(craft.TotalCostFunds * Strategies.PartCostMultiplier);

    public bool TryUnlockTechNode(string nodeId)
    {
        double sci = SpendableScience;
        double rdCap = Facilities.GetMaxResearchNodeCost(Mode);
        if (!TechTree.TryUnlockNode(nodeId, ref sci, rdCap))
            return false;
        SpendableScience = sci;
        SaveCareerToDisk();
        return true;
    }

    public bool TryUpgradeFacility(FacilityType facility)
    {
        double f = Funds;
        if (!Facilities.TryUpgrade(facility, ref f))
            return false;
        Funds = f;
        SaveCareerToDisk();
        return true;
    }

    public bool TryAcceptContract(string contractId, out ContractDefinition? accepted)
    {
        double f = Funds;
        int slots = Facilities.GetMaxActiveContracts(Mode);
        if (!Contracts.TryAcceptContract(contractId, slots, ref f, out accepted))
            return false;
        Funds = f;
        SaveCareerToDisk();
        return true;
    }

    public bool TryCancelContract(string contractId)
    {
        double f = Funds;
        double r = Reputation;
        if (!Contracts.CancelActiveContract(contractId, ref f, ref r))
            return false;
        Funds = f;
        Reputation = r;
        SaveCareerToDisk();
        return true;
    }

    public bool TryDeclineContract(string contractId)
    {
        if (!Contracts.DeclineContract(contractId, Reputation))
            return false;
        SaveCareerToDisk();
        return true;
    }

    public void EnsureStarterCraftPresetsSaved()
    {
        if (PartRegistry.All.Count == 0)
            return;

        try
        {
            Directory.CreateDirectory(CraftsSaveDirectory);
            SaveCraftIfMissing("flea_starter", StarterCraftFactory.CreateFleaStarter(PartRegistry));
            SaveCraftIfMissing("hopper", StarterCraftFactory.CreateHopper(PartRegistry));
            SaveCraftIfMissing("orbiter_1", StarterCraftFactory.CreateOrbiter1(PartRegistry));
            SaveCraftIfMissing("selene_explorer", StarterCraftFactory.CreateLunarLander(PartRegistry));
            if (PartRegistry.TryGet("docking_port_jr", out _))
                SaveCraftIfMissing("gemini_docking", StarterCraftFactory.CreateOrbitalShuttle(PartRegistry));
            if (PartRegistry.TryGet("jet_whiplash", out _))
                SaveCraftIfMissing("aerodart_jet", StarterCraftFactory.CreateAeroDartJet(PartRegistry));
            if (PartRegistry.TryGet("ion_dawn", out _))
                SaveCraftIfMissing("scansat_ion_probe", StarterCraftFactory.CreateScanSatIonProbe(PartRegistry));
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
        string safeName = SanitizeFileName(craft.Name, "craft");
        string path = Path.Combine(CraftsSaveDirectory, $"{safeName}.craft.json");
        File.WriteAllText(path, craft.SerializeToJson());
        return path;
    }

    public string SaveSubassemblyToDisk(VesselGraph sub)
    {
        Directory.CreateDirectory(SubassembliesSaveDirectory);
        string safeName = SanitizeFileName(sub.Name, "subassembly");
        string path = Path.Combine(SubassembliesSaveDirectory, $"{safeName}.sub.json");
        File.WriteAllText(path, sub.SerializeToJson());
        return path;
    }

    public List<(string Name, string FullPath)> ListSubassemblies()
    {
        var results = new List<(string, string)>();
        if (!Directory.Exists(SubassembliesSaveDirectory))
            return results;
        foreach (string file in Directory.EnumerateFiles(SubassembliesSaveDirectory, "*.sub.json").OrderBy(f => f))
            results.Add((Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file)), file));
        return results;
    }

    private static string SanitizeFileName(string raw, string fallback)
    {
        string safe = string.Concat(raw.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_')).Trim('_');
        return string.IsNullOrWhiteSpace(safe) ? fallback : safe;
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
    public void GoToSpaceCenter() => GetTree().ChangeSceneToFile("res://scenes/SpaceCenter.tscn");
    public void GoToVab(bool sphRunwayMode = false)
    {
        LaunchFromRunway = sphRunwayMode;
        GetTree().ChangeSceneToFile("res://scenes/VAB.tscn");
    }

    public void GoToMissionControl(int initialTab = 0)
    {
        InitialMissionControlTab = initialTab;
        GetTree().ChangeSceneToFile("res://scenes/MissionControl.tscn");
    }

    public int InitialMissionControlTab { get; set; }

    public bool ValidateCraftForLaunch(VesselGraph craft, out string blockingReason)
    {
        blockingReason = "";
        if (craft.PartCount == 0)
        {
            blockingReason = "Craft has no parts!";
            return false;
        }
        if (Mode != GameMode.Career)
            return true;

        int maxParts = Facilities.GetMaxPartCount(Mode);
        if (craft.PartCount > maxParts)
        {
            blockingReason = $"Part count ({craft.PartCount}) exceeds VAB Level {Facilities.GetLevel(FacilityType.Vab)} limit ({maxParts}) — Upgrade VAB!";
            return false;
        }

        var massProps = SimCore.Physics.CompoundBodySolver.Compute(craft);
        double maxMass = Facilities.GetMaxLaunchMassKg(Mode);
        if (massProps.TotalMassKg > maxMass)
        {
            blockingReason = $"Mass ({massProps.TotalMassKg / 1000.0:F1}t) exceeds Launch Pad Level {Facilities.GetLevel(FacilityType.LaunchPad)} limit ({maxMass / 1000.0:F0}t) — Upgrade Launch Pad!";
            return false;
        }

        double height = massProps.HighestPointLocalY - massProps.LowestPointLocalY;
        double maxHeight = Facilities.GetMaxLaunchHeightMeters(Mode);
        if (height > maxHeight)
        {
            blockingReason = $"Height ({height:F1}m) exceeds Launch Pad limit ({maxHeight:F0}m) — Upgrade Launch Pad!";
            return false;
        }

        double effectiveCost = GetEffectiveCraftCost(craft);
        if (effectiveCost > Funds + 1e-6)
        {
            blockingReason = $"Insufficient Funds: Craft costs ${effectiveCost:N0} (Available: ${Funds:N0}) — Accept a Contract in Mission Control!";
            return false;
        }

        foreach (var p in craft.Parts)
        {
            if (!TechTree.IsPartUnlocked(p.PartId, sandboxMode: false))
            {
                blockingReason = $"Part '{p.Definition.Name}' is not researched yet — Unlock it in R&D!";
                return false;
            }
        }

        return true;
    }

    public void LaunchCraft(VesselGraph craft, bool? fromRunway = null)
    {
        ActiveCraft = craft.Clone();
        LaunchFromRunway = fromRunway ?? craft.IsSpaceplane;
        if (Mode == GameMode.Career)
        {
            double cost = GetEffectiveCraftCost(craft);
            Funds = System.Math.Max(0.0, Funds - cost);
            SaveCareerToDisk();
        }
        QuickSave = null;
        GetTree().ChangeSceneToFile("res://scenes/Flight.tscn");
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private sealed class SciencePackDto
    {
        public List<ScienceExperimentDef> Experiments { get; set; } = [];
    }
}
