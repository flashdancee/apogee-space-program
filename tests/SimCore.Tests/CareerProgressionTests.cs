using Apogee.SimCore.Career;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Xunit;

namespace Apogee.SimCore.Tests;

/// <summary>
/// End-to-end tests of the authentic KSP Career Progression Loop:
/// Day-1 Start Node -> Accept 1,000 m Contract (+Advance Funds) -> Launch Flea-1 ->
/// Automatic World-Firsts Milestones -> Transmit vs. Recover Biome Science ->
/// Vessel Recovery Science &amp; Funds Refund -> Research 5-Sci Tech Nodes ->
/// Facility Upgrade Limits &amp; Enforcement -> Persistent CareerSaveData JSON Roundtrip.
/// </summary>
public sealed class CareerProgressionTests
{
    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !Directory.Exists(Path.Combine(dir, "src", "Game", "data")))
            dir = Path.GetDirectoryName(dir) ?? "";
        return dir;
    }

    [Fact]
    public void Day1CareerLoop_FleaLaunch_Completes1000mContract_WorldFirsts_ScienceAndUnlocksTier1()
    {
        string root = FindRepoRoot();
        var parts = PartRegistry.LoadFromDirectory(Path.Combine(root, "src", "Game", "data", "parts"));
        var tree = TechTree.LoadFromFile(Path.Combine(root, "src", "Game", "data", "career", "tech_tree.json"));
        var contracts = ContractManager.LoadFromFile(Path.Combine(root, "src", "Game", "data", "career", "contracts.json"));
        var facilities = new FacilityManager();
        var worldFirsts = new WorldFirstsTracker();
        var science = new ScienceLedger();
        var aurelia = SolarSystem.CreateDefaultStarterSystem().Homeworld;

        Assert.True(parts.All.Count >= 32, $"Expected >= 32 parts, found {parts.All.Count}");

        // 1. Day-1 Career starts with $25,000 Funds, 0 Science, Level-1 Facilities
        double funds = 25_000.0;
        double spendableScience = 0.0;
        double reputation = 0.0;

        // Verify Flea-1 starter rocket uses ONLY Start-node unlocked parts and fits Level-1 Pad (<= 18t, <= 30 parts)
        var flea = StarterCraftFactory.CreateFleaStarter(parts);
        foreach (var p in flea.Parts)
            Assert.True(tree.IsPartUnlocked(p.PartId, sandboxMode: false), $"Starter rocket part '{p.PartId}' should be unlocked in Start node!");
        var fleaDv = DeltaVCalculator.Compute(flea);
        Assert.True(fleaDv.WetMassKg <= facilities.GetMaxLaunchMassKg(GameMode.Career));
        Assert.True(flea.PartCount <= facilities.GetMaxPartCount(GameMode.Career));
        Assert.True(fleaDv.Stages[0].TwrSeaLevel > 3.5, "Flea-1 should leap cleanly off the pad!");

        // 2. Accept the two Day-1 storyline contracts in Mission Control (collect Advance Funds!)
        int maxSlots = facilities.GetMaxActiveContracts(GameMode.Career);
        Assert.Equal(3, maxSlots);
        Assert.True(contracts.TryAcceptContract("launch_first_vessel", maxSlots, ref funds, out var c1));
        Assert.True(contracts.TryAcceptContract("gather_aurelia_science", maxSlots, ref funds, out var c2));
        Assert.True(funds > 30_000.0); // 25k + 4k + 2.5k advances

        // Pay for rocket build
        funds -= flea.TotalCostFunds;

        // 3. Fly to 3,800 m at 260 m/s -> triggers World-Firsts records (1km, 3.5km, 150m/s) + 1,000 m Contract!
        var wf = worldFirsts.Evaluate("aurelia", altitudeAslMeters: 3_800.0, surfaceSpeedMs: 260.0, distanceFromPadMeters: 1_200.0, isStableOrbit: false);
        Assert.Contains(wf, m => m.Id == "alt_1km");
        Assert.Contains(wf, m => m.Id == "alt_3_5km");
        Assert.Contains(wf, m => m.Id == "spd_150");
        Assert.Contains(wf, m => m.Id == "dist_1km");
        foreach (var m in wf)
        {
            funds += m.RewardFunds;
            spendableScience += m.RewardScience;
            reputation = CareerSaveData.ApplyReputationGain(reputation, m.RewardReputation);
        }

        // 4. Collect Mystery Goo (Keep for 100% recovery) + Crew Report (Transmit 100%)
        var gooPreview = science.PreviewExperiment("mystery_goo", "Mystery Goo", 10.0, 13.0, 0.30, aurelia, "LaunchPad", FlightSituation.FlyingLow, true, transmit: false);
        var gooTxPreview = science.PreviewExperiment("mystery_goo", "Mystery Goo", 10.0, 13.0, 0.30, aurelia, "LaunchPad", FlightSituation.FlyingLow, true, transmit: true);
        Assert.NotNull(gooPreview);
        Assert.NotNull(gooTxPreview);
        Assert.True(gooPreview!.SciencePoints > gooTxPreview!.SciencePoints, "Recovering Mystery Goo must yield significantly more Science than transmitting at 30%!");

        var committedGoo = science.CommitReport(gooPreview)!;
        spendableScience += committedGoo.SciencePoints;

        // Evaluate contracts now that we've exceeded 1,000 m AND gathered Aurelia science
        var doneContracts = contracts.EvaluateFlight(new FlightContractSnapshot(
            CurrentBodyId: "aurelia", AltitudeAslMeters: 3_800.0, SurfaceSpeedMs: 260.0,
            PeriapsisAltitudeMeters: -500_000.0, ApoapsisAltitudeMeters: 4_000.0,
            IsHyperbolic: false, IsLanded: false, MaxAltitudeMeters: 3_800.0,
            HasDockedThisMission: false, HasGatheredScienceOnBodyThisMission: true,
            ActiveVesselPartIds: flea.GetPartIdSet(), BodiesWithPlantedFlags: new HashSet<string>()), reputation);

        Assert.Equal(2, doneContracts.Count);
        foreach (var c in doneContracts)
        {
            funds += c.RewardFunds;
            spendableScience += c.RewardScience;
            reputation = CareerSaveData.ApplyReputationGain(reputation, c.RewardReputation);
        }

        // 5. Safe vessel recovery grants flight recovery bonus + near-KSC funds refund
        double recoveryBonus = science.AwardVesselRecoveryBonus(maxAltitudeMeters: 3_800.0, achievedOrbit: false, new HashSet<string> { "Aurelia" });
        Assert.Equal(5.0, recoveryBonus);
        spendableScience += recoveryBonus;

        double refundFrac = ScienceLedger.ComputeRecoveryRefundFraction(distanceFromSpaceCenterMeters: 1_200.0, aurelia.RadiusMeters);
        Assert.InRange(refundFrac, 0.95, 0.98);
        funds += flea.TotalCostFunds * refundFrac;

        // 6. Player now has plenty of Science (>25 Sci) to unlock BOTH Tier-1 nodes (Basic Rocketry + Engineering 101)!
        double rdCap = facilities.GetMaxResearchNodeCost(GameMode.Career);
        Assert.Equal(100.0, rdCap);
        Assert.True(tree.TryUnlockNode("basic_rocketry", ref spendableScience, rdCap));
        Assert.True(tree.TryUnlockNode("engineering_101", ref spendableScience, rdCap));
        Assert.True(tree.IsPartUnlocked("engine_swivel", sandboxMode: false));
        Assert.True(tree.IsPartUnlocked("decoupler_stack_125", sandboxMode: false));
        Assert.True(tree.IsPartUnlocked("sci_thermometer", sandboxMode: false));
        Assert.True(tree.IsPartUnlocked("antenna_comm16", sandboxMode: false));

        // 7. Heavy Rocketry (110 Sci) is blocked by Level-1 R&D Facility cap (<= 100 Sci) until upgraded!
        double hugeSci = 300.0;
        tree.TryUnlockNode("general_rocketry", ref hugeSci, rdCap);
        Assert.False(tree.CanUnlockNode("heavy_rocketry", hugeSci, facilities.GetMaxResearchNodeCost(GameMode.Career)));
        double upgradeFunds = 100_000.0;
        Assert.True(facilities.TryUpgrade(FacilityType.ResearchAndDevelopment, ref upgradeFunds));
        Assert.Equal(2, facilities.GetLevel(FacilityType.ResearchAndDevelopment));
        Assert.True(facilities.CanTakeSurfaceSamples(GameMode.Career));
        Assert.True(tree.TryUnlockNode("heavy_rocketry", ref hugeSci, facilities.GetMaxResearchNodeCost(GameMode.Career)));
    }

    [Fact]
    public void CareerSaveData_JsonRoundtripPreservesFullProgression()
    {
        var save = new CareerSaveData
        {
            ProgramName = "Apollo Test",
            Mode = GameMode.Career,
            Funds = 42_500.0,
            SpendableScience = 18.5,
            Reputation = 145.0,
            FacilityLevels = new Dictionary<FacilityType, int> { [FacilityType.LaunchPad] = 2, [FacilityType.Vab] = 1 },
            UnlockedTechNodes = ["start", "basic_rocketry", "engineering_101"],
            AcceptedContracts = ["high_altitude_5km"],
            CompletedContracts = ["launch_first_vessel", "gather_aurelia_science"],
            AchievedWorldFirsts = ["alt_1km", "spd_150"]
        };

        string json = save.ToJson();
        var loaded = CareerSaveData.FromJson(json);

        Assert.Equal("Apollo Test", loaded.ProgramName);
        Assert.Equal(GameMode.Career, loaded.Mode);
        Assert.Equal(42_500.0, loaded.Funds);
        Assert.Equal(18.5, loaded.SpendableScience);
        Assert.Equal(2, loaded.FacilityLevels[FacilityType.LaunchPad]);
        Assert.Contains("basic_rocketry", loaded.UnlockedTechNodes);
        Assert.Contains("launch_first_vessel", loaded.CompletedContracts);
        Assert.Contains("alt_1km", loaded.AchievedWorldFirsts);
    }
}
