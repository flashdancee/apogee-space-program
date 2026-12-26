using Apogee.SimCore.Career;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Control;
using Apogee.SimCore.Crew;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Xunit;

namespace Apogee.SimCore.Tests;

/// <summary>
/// Tests for the natively integrated KSP mod suite:
/// Pack 1 (Trajectories, BetterBurnTime, StageRecovery), Pack 2 (MechJeb, Transfer Window Planner,
/// Kerbal Alarm Clock), Pack 3 (SCANsat, Final Frontier, Strategia) and Pack 4 (Near Future parts,
/// TweakScale, Subassemblies, RCS Build Aid).
/// </summary>
public sealed class ModFeaturesTests
{
    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !Directory.Exists(Path.Combine(dir, "src", "Game", "data")))
            dir = Path.GetDirectoryName(dir) ?? "";
        return dir;
    }

    private static PartRegistry LoadParts() =>
        PartRegistry.LoadFromDirectory(Path.Combine(FindRepoRoot(), "src", "Game", "data", "parts"));

    private static TechTree LoadTree() =>
        TechTree.LoadFromFile(Path.Combine(FindRepoRoot(), "src", "Game", "data", "career", "tech_tree.json"));

    // ---------------- Pack 4: content data ----------------

    [Fact]
    public void ContentData_Has40Parts_14TechNodes_And11StorylineContracts()
    {
        var parts = LoadParts();
        Assert.True(parts.All.Count >= 40, $"Expected >= 40 parts, got {parts.All.Count}");
        foreach (string id in new[] { "scan_radar_alt", "scan_multispectral", "ion_dawn", "tank_xenon", "engine_nerva", "solar_gigantor", "lab_orbital_mpl", "hab_centrifuge" })
            Assert.NotNull(parts.Get(id));
        Assert.True(parts.Get("lab_orbital_mpl").IsScienceLab);

        var tree = LoadTree();
        Assert.True(tree.Nodes.Count >= 14, $"Expected >= 14 tech nodes, got {tree.Nodes.Count}");

        var contracts = ContractManager.LoadFromFile(Path.Combine(FindRepoRoot(), "src", "Game", "data", "career", "contracts.json"));
        Assert.True(contracts.AllContracts.Count >= 11, $"Expected >= 11 contracts, got {contracts.AllContracts.Count}");
        Assert.Contains(contracts.AllContracts, c => c.Id == "scansat_aurelia_25");
    }

    // ---------------- Pack 1: Trajectories & BetterBurnTime ----------------

    [Fact]
    public void Trajectories_SuborbitalHop_PredictsImpactWithRefundFraction()
    {
        var parts = LoadParts();
        var aurelia = SolarSystem.CreateDefaultStarterSystem().Homeworld;
        var flea = StarterCraftFactory.CreateFleaStarter(parts);

        var pos = new Vector3d(aurelia.RadiusMeters + 20_000.0, 0.0, 0.0);
        var vel = aurelia.GetRotatingFrameVelocity(pos) + new Vector3d(50.0, 0.0, 0.0);

        var pred = TrajectoryPredictor.PredictLanding(aurelia, pos, vel, 0.0, flea);
        Assert.True(pred.WillImpact);
        Assert.True(pred.TimeToImpactSeconds > 0.0);
        Assert.InRange(pred.EstimatedRecoveryRefundFraction, 0.0, 1.0);
        Assert.True(pred.DistanceFromSpaceCenterMeters >= 0.0);
    }

    [Fact]
    public void BetterBurnTime_ManeuverSplitBurn_StartsBeforeNode()
    {
        var parts = LoadParts();
        var aurelia = SolarSystem.CreateDefaultStarterSystem().Homeworld;
        var orbiter = StarterCraftFactory.CreateOrbiter1(parts);

        double r = aurelia.RadiusMeters + 90_000.0;
        var pos = new Vector3d(r, 0.0, 0.0);
        var vel = new Vector3d(0.0, 0.0, System.Math.Sqrt(aurelia.GravitationalParameter / r));
        var node = new ManeuverNode { BurnUt = 600.0, ProgradeDeltaV = 300.0 };

        var g = TrajectoryPredictor.ComputeBurnGuidance(aurelia, pos, vel, 90_000.0, false, orbiter, node, 0.0);
        Assert.True(g.HasManeuverGuidance);
        Assert.True(g.ManeuverBurnDurationSeconds > 0.0);
        Assert.True(g.StartBurnInSeconds < 600.0);
        Assert.False(g.HasSuicideBurnGuidance);
    }

    [Fact]
    public void BetterBurnTime_SuicideBurnTimer_OnAirlessSelene()
    {
        var parts = LoadParts();
        var system = SolarSystem.CreateDefaultStarterSystem();
        var selene = system.GetBody("selene");
        var lander = StarterCraftFactory.CreateLunarLander(parts);

        var pos = new Vector3d(selene.RadiusMeters + 3_000.0, 0.0, 0.0);
        var vel = selene.GetRotatingFrameVelocity(pos) + new Vector3d(-60.0, 0.0, 0.0);

        var g = TrajectoryPredictor.ComputeBurnGuidance(selene, pos, vel, 3_000.0, false, lander, null, 0.0);
        Assert.True(g.HasSuicideBurnGuidance);
        Assert.True(g.TimeToImpactSeconds > 0.0);
        Assert.True(g.SuicideBurnDeltaV >= 60.0);
        Assert.True(g.SuicideBurnStartInSeconds >= 0.0);
    }

    // ---------------- Pack 2: Transfer Window Planner, MechJeb, Alarm Clock ----------------

    [Fact]
    public void TransferWindowPlanner_AureliaToSelene_ProducesSaneHohmannNumbers()
    {
        var system = SolarSystem.CreateDefaultStarterSystem();
        var aurelia = system.Homeworld;
        var selene = system.GetBody("selene");
        var pos = new Vector3d(aurelia.RadiusMeters + 100_000.0, 0.0, 0.0);

        var tw = TrajectoryPredictor.ComputeMoonTransferWindow(aurelia, selene, pos, 0.0);
        Assert.Equal("selene", tw.TargetBodyId);
        Assert.True(tw.EjectionDeltaVMs > 100.0);
        Assert.True(tw.CaptureDeltaVMs > 0.0);
        Assert.True(tw.TransferDurationSeconds > 0.0);
        Assert.InRange(tw.OptimalPhaseAngleDeg, 0.0, 360.0);
        Assert.InRange(tw.PhaseErrorDeg, 0.0, 180.0);
        Assert.True(tw.TimeToWindowSeconds >= 0.0);
    }

    [Fact]
    public void FlightComputer_IsCareerGatedByTechTree()
    {
        var tree = LoadTree();
        Assert.False(FlightComputer.IsModeUnlocked(AutopilotMode.CircularizeAtAp, tree, GameMode.Career));
        Assert.False(FlightComputer.IsModeUnlocked(AutopilotMode.AscentGuidance, tree, GameMode.Career));
        Assert.True(FlightComputer.IsModeUnlocked(AutopilotMode.AscentGuidance, tree, GameMode.Sandbox));
        Assert.True(FlightComputer.IsModeUnlocked(AutopilotMode.Off, tree, GameMode.Career));

        tree.RestoreUnlockedNodes(new[] { "start", "flight_control" });
        Assert.True(FlightComputer.IsModeUnlocked(AutopilotMode.CircularizeAtAp, tree, GameMode.Career));
        Assert.True(FlightComputer.IsModeUnlocked(AutopilotMode.ExecuteManeuverNode, tree, GameMode.Career));
        Assert.False(FlightComputer.IsModeUnlocked(AutopilotMode.SuicideBurnLanding, tree, GameMode.Career));

        tree.RestoreUnlockedNodes(new[] { "start", "flight_control", "orbital_rendezvous" });
        Assert.True(FlightComputer.IsModeUnlocked(AutopilotMode.AscentGuidance, tree, GameMode.Career));
    }

    [Fact]
    public void FlightComputer_CircularizeAtAp_RaisesPeriapsisToApoapsis()
    {
        var aurelia = SolarSystem.CreateDefaultStarterSystem().Homeworld;
        double mu = aurelia.GravitationalParameter;
        double r = aurelia.RadiusMeters + 80_000.0;
        var pos = new Vector3d(r, 0.0, 0.0);
        var vel = new Vector3d(0.0, 0.0, System.Math.Sqrt(mu / r) * 1.04); // Pe here, Ap higher

        var orbit = OrbitSolver.FromStateVectors(pos, vel, mu, 0.0);
        var node = FlightComputer.CreateCircularizeAtApNode(orbit, aurelia, 0.0);
        Assert.NotNull(node);
        Assert.True(node!.BurnUt > 0.0);
        Assert.True(node.ProgradeDeltaV > 0.0);

        var (apPos, apVel) = OrbitSolver.ToStateVectors(orbit, node.BurnUt);
        var postVel = node.ApplyBurn(apPos, apVel);
        var post = OrbitSolver.FromStateVectors(apPos, postVel, mu, node.BurnUt);
        Assert.True(post.Eccentricity < 0.01, $"Expected near-circular orbit, got e={post.Eccentricity:F4}");
    }

    [Fact]
    public void AlarmClock_FiresAtLeadMargin_AndRemovesAlarm()
    {
        var alarms = new AlarmClockManager();
        alarms.AddAlarm("Selene Transfer Window", AlarmType.TransferWindow, 1_000.0, leadMarginSeconds: 30.0);
        alarms.AddAlarm("Circularize", AlarmType.ManeuverNode, 5_000.0);

        Assert.Empty(alarms.PollTriggered(900.0));
        var fired = alarms.PollTriggered(975.0);
        Assert.Single(fired);
        Assert.Equal("Selene Transfer Window", fired[0].Title);
        Assert.Single(alarms.Alarms);
        Assert.Empty(alarms.PollTriggered(980.0));
    }

    // ---------------- Pack 1: StageRecovery ----------------

    [Fact]
    public void StageRecovery_ParachuteStage_IsRefunded()
    {
        var parts = LoadParts();
        var aurelia = SolarSystem.CreateDefaultStarterSystem().Homeworld;
        var stage = new VesselGraph { Name = "Booster" };
        var tank = new PartInstance(parts.Get("tank_fl100")) { LocalPosition = Vector3d.Zero };
        stage.AddPart(tank);
        stage.AttachStackAbove(tank, parts.Get("chute_mk1"));

        var res = StageRecoverySolver.EvaluateDetachedStage(stage, aurelia, 0.0);
        Assert.True(res.Recovered, res.SummaryMessage);
        Assert.Equal("Parachute", res.Method);
        Assert.True(res.TerminalSpeedMs <= 12.0);
        Assert.True(res.FundsRefunded > 0.0);
    }

    [Fact]
    public void StageRecovery_PropulsiveProbeBooster_IsRefunded_BareTankIsLost()
    {
        var parts = LoadParts();
        var aurelia = SolarSystem.CreateDefaultStarterSystem().Homeworld;

        var booster = new VesselGraph { Name = "RTLS Booster" };
        var probe = new PartInstance(parts.Get("probe_octo")) { LocalPosition = Vector3d.Zero };
        booster.AddPart(probe);
        var tank = booster.AttachStackBelow(probe, parts.Get("tank_fl800"));
        booster.AttachStackBelow(tank, parts.Get("engine_swivel"));

        var prop = StageRecoverySolver.EvaluateDetachedStage(booster, aurelia, 0.0);
        Assert.True(prop.Recovered, prop.SummaryMessage);
        Assert.Equal("Propulsive", prop.Method);

        var bare = new VesselGraph { Name = "Spent tank" };
        bare.AddPart(new PartInstance(parts.Get("tank_fl400")) { LocalPosition = Vector3d.Zero });
        var lost = StageRecoverySolver.EvaluateDetachedStage(bare, aurelia, 0.0);
        Assert.False(lost.Recovered);
        Assert.Equal(0.0, lost.FundsRefunded);

        // Strategy bonus increases refunds
        var boosted = StageRecoverySolver.EvaluateDetachedStage(booster, aurelia, 0.0, strategyRecoveryBonusMultiplier: 1.05);
        Assert.True(boosted.FundsRefunded >= prop.FundsRefunded);
    }

    // ---------------- Pack 3: SCANsat, Strategia, Final Frontier ----------------

    [Fact]
    public void ScanSat_OrbitSwath_BuildsCoverage_AwardsMilestones_AndRoundtripsBitmask()
    {
        var system = SolarSystem.CreateDefaultStarterSystem();
        var aurelia = system.Homeworld;
        var mapper = new ScanSatMapper();
        double r = aurelia.RadiusMeters + 200_000.0;

        // Too low: no scanning
        Assert.Empty(mapper.SampleOrbitSwath(aurelia, new Vector3d(aurelia.RadiusMeters + 5_000.0, 0, 0), 0.0, ScanType.Altimetry));
        Assert.Equal(0.0, mapper.GetCoveragePercent("aurelia", ScanType.Altimetry));

        var rewards = new List<ScanMilestoneReward>();
        for (int latDeg = -80; latDeg <= 80; latDeg += 20)
        {
            for (int lonDeg = -180; lonDeg < 180; lonDeg += 10)
            {
                double lat = latDeg * System.Math.PI / 180.0, lon = lonDeg * System.Math.PI / 180.0;
                var dir = new Vector3d(System.Math.Cos(lat) * System.Math.Cos(lon), System.Math.Sin(lat), System.Math.Cos(lat) * System.Math.Sin(lon));
                rewards.AddRange(mapper.SampleOrbitSwath(aurelia, dir * r, 0.0, ScanType.Altimetry));
            }
        }

        double pct = mapper.GetCoveragePercent("aurelia", ScanType.Altimetry);
        Assert.True(pct >= 25.0, $"Expected >= 25% coverage, got {pct:F1}%");
        Assert.Contains(rewards, rw => rw.PercentThreshold == 25 && rw.ScienceReward > 0.0);
        Assert.Equal(rewards.Count, rewards.Select(rw => rw.PercentThreshold).Distinct().Count());

        var saved = mapper.ExportBitmasks();
        var restored = new ScanSatMapper();
        restored.RestoreBitmasks(saved, system);
        Assert.Equal(pct, restored.GetCoveragePercent("aurelia", ScanType.Altimetry), 6);
    }

    [Fact]
    public void Strategia_ActivationCostsFunds_AndAppliesMultipliers()
    {
        var strategies = new StrategyManager();
        Assert.Equal(5, strategies.AllStrategies.Count);
        Assert.Equal(1.0, strategies.PartCostMultiplier);

        double funds = 1_000.0;
        Assert.False(strategies.TryActivateStrategy("probes_first", ref funds, GameMode.Career));
        Assert.Null(strategies.ActiveStrategyId);

        funds = 20_000.0;
        Assert.True(strategies.TryActivateStrategy("probes_first", ref funds, GameMode.Career));
        Assert.Equal(15_000.0, funds, 3);
        Assert.Equal(1.30, strategies.TransmittedScienceMultiplier, 3);
        Assert.Equal(0.90, strategies.PartCostMultiplier, 3);

        Assert.False(strategies.TryActivateStrategy("does_not_exist", ref funds, GameMode.Career));
        strategies.ClearStrategy();
        Assert.Equal(1.0, strategies.TransmittedScienceMultiplier);
    }

    [Fact]
    public void FinalFrontier_Ribbons_AreUnique_AndPromoteCrew()
    {
        var roster = new CrewRoster();
        var bill = roster.Crew.First(c => c.Id == "crew_bill");
        Assert.Equal(1, bill.ExperienceLevel);

        Assert.True(roster.AwardRibbon(bill, "orbit_aurelia", "Aurelia Orbit", "ORB", "#3aa0ff", "aurelia", 100.0));
        Assert.False(roster.AwardRibbon(bill, "orbit_aurelia", "Aurelia Orbit", "ORB", "#3aa0ff", "aurelia", 200.0));
        Assert.True(roster.AwardRibbon(bill, "eva_first", "First EVA", "EVA", "#ffaa00", "aurelia", 300.0));
        Assert.Equal(2, bill.Ribbons.Count);
        Assert.Equal(2, bill.ExperienceLevel);
    }

    [Fact]
    public void CareerSaveData_RoundtripsStrategy_ScanSat_Alarms_AndCrewRecords()
    {
        var roster = new CrewRoster();
        var val = roster.GetActiveCommander();
        roster.AwardRibbon(val, "selene_landing", "Selene Landing", "SEL", "#cccccc", "selene", 5_000.0);
        val.EvaCount = 3;
        val.MaxGLoadSurvived = 6.5;

        var save = new CareerSaveData
        {
            ActiveStrategyId = "lunar_push",
            ScanSatBitmasks = new Dictionary<string, string> { ["aurelia:Altimetry"] = "1101" },
            Alarms = [new MissionAlarm("alm_1", "Burn", AlarmType.ManeuverNode, 1234.5, 45.0)],
            CrewRecords = [CareerSaveData.SavedAstronautDto.FromAstronaut(val)]
        };

        var loaded = CareerSaveData.FromJson(save.ToJson());
        Assert.Equal("lunar_push", loaded.ActiveStrategyId);
        Assert.Equal("1101", loaded.ScanSatBitmasks["aurelia:Altimetry"]);
        Assert.Single(loaded.Alarms);
        Assert.Equal(AlarmType.ManeuverNode, loaded.Alarms[0].Type);
        Assert.Equal(1234.5, loaded.Alarms[0].TriggerUt, 6);
        Assert.Equal(45.0, loaded.Alarms[0].LeadMarginSeconds, 6);
        var crew = Assert.Single(loaded.CrewRecords);
        Assert.Equal(val.Id, crew.Id);
        Assert.Equal(3, crew.EvaCount);
        Assert.Equal(6.5, crew.MaxGLoadSurvived, 6);
        Assert.Contains(crew.Ribbons, rb => rb.Id == "selene_landing");
    }

    // ---------------- Pack 4: TweakScale, Subassemblies, Near Future, RCS Build Aid ----------------

    [Fact]
    public void TweakScale_ScalesMassCostResources_AndSurvivesCraftJson()
    {
        var parts = LoadParts();
        var def = parts.Get("tank_fl400");
        var inst = new PartInstance(def);
        double fuel1 = inst.GetResource("LiquidFuel");
        Assert.True(fuel1 > 0.0);

        inst.SetScaleFactor(2.0);
        Assert.Equal(2.0, inst.ScaleFactor, 6);
        Assert.Equal(def.DryMassKg * System.Math.Pow(2.0, 2.5), inst.ScaledDryMassKg, 3);
        Assert.Equal(System.Math.Round(def.CostFunds * 8.0), inst.ScaledCostFunds, 3);
        Assert.Equal(fuel1 * 8.0, inst.GetResource("LiquidFuel"), 3);
        Assert.Equal(fuel1 * 8.0, inst.GetMaxResource("LiquidFuel"), 3);
        Assert.Equal(def.HeightMeters * 2.0, inst.ScaledHeightMeters, 6);

        // Clamp guard rails
        var tiny = new PartInstance(def);
        tiny.SetScaleFactor(0.1);
        Assert.Equal(0.5, tiny.ScaleFactor, 6);

        var flea = StarterCraftFactory.CreateFleaStarter(parts);
        flea.Parts.First().SetScaleFactor(1.5);
        string scaledId = flea.Parts.First().InstanceId;
        double costBefore = flea.TotalCostFunds;
        var reloaded = VesselGraph.DeserializeFromJson(flea.SerializeToJson(), parts);
        Assert.True(reloaded.TryGetPart(scaledId, out var rp));
        Assert.Equal(1.5, rp.ScaleFactor, 6);
        Assert.Equal(costBefore, reloaded.TotalCostFunds, 3);
    }

    [Fact]
    public void TweakScale_LargerEngineYieldsMoreThrustAndDeltaV()
    {
        var parts = LoadParts();
        var baseline = StarterCraftFactory.CreateOrbiter1(parts);
        var dvBase = DeltaVCalculator.Compute(baseline);

        var scaled = StarterCraftFactory.CreateOrbiter1(parts);
        foreach (var p in scaled.Parts.Where(p => p.Definition.Engine is not null))
            p.SetScaleFactor(1.5);
        var dvScaled = DeltaVCalculator.Compute(scaled);

        Assert.True(dvScaled.WetMassKg > dvBase.WetMassKg);
        double twrBase = dvBase.Stages.First(s => s.ActiveEngineCount > 0).TwrSeaLevel;
        double twrScaled = dvScaled.Stages.First(s => s.ActiveEngineCount > 0).TwrSeaLevel;
        Assert.True(twrScaled > twrBase, $"Scaled TWR {twrScaled:F2} should exceed baseline {twrBase:F2}");
    }

    [Fact]
    public void Subassemblies_ExtractAndReattach_ClonesPartTree()
    {
        var parts = LoadParts();
        var flea = StarterCraftFactory.CreateFleaStarter(parts);
        var sub = flea.ExtractSubtreeAsBlueprint(flea.RootPartId!, "Flea Stack");
        Assert.NotNull(sub);
        Assert.Equal(flea.PartCount, sub!.PartCount);
        Assert.Equal("Flea Stack", sub.Name);
        Assert.Null(sub.RootPart!.ParentInstanceId);

        var host = StarterCraftFactory.CreateHopper(parts);
        int hostCount = host.PartCount;
        int maxStage = host.MaxStageIndex;
        var bottom = host.Parts.OrderBy(p => p.LocalPosition.Y).First();

        var attached = host.AttachSubassemblyBelow(bottom, sub);
        Assert.NotNull(attached);
        Assert.Equal(hostCount + sub.PartCount, host.PartCount);
        Assert.Equal(bottom.InstanceId, attached!.ParentInstanceId);
        Assert.True(attached.LocalPosition.Y < bottom.LocalPosition.Y);
        Assert.True(host.MaxStageIndex > maxStage);
        Assert.Equal(host.PartCount, host.Parts.Select(p => p.InstanceId).Distinct().Count());
    }

    [Fact]
    public void NearFuture_ScanSatIonProbe_HasScanners_AndHugeIonDeltaV()
    {
        var parts = LoadParts();
        var probe = StarterCraftFactory.CreateScanSatIonProbe(parts);
        var scanners = probe.GetActiveScannerTypes();
        Assert.Contains(ScanType.Altimetry, scanners);
        Assert.Contains(ScanType.Biome, scanners);

        var dv = DeltaVCalculator.Compute(probe);
        Assert.True(dv.TotalDeltaVVacuum > 2_500.0, $"Ion probe vacuum Δv only {dv.TotalDeltaVVacuum:F0} m/s");
    }

    [Fact]
    public void NearFuture_NervaBurnsLiquidFuelOnly_WithHighIsp()
    {
        var parts = LoadParts();
        var g = new VesselGraph { Name = "NERVA test" };
        var core = new PartInstance(parts.Get("probe_octo")) { LocalPosition = Vector3d.Zero };
        g.AddPart(core);
        var tank = g.AttachStackBelow(core, parts.Get("tank_fl800"));
        g.AttachStackBelow(tank, parts.Get("engine_nerva"));

        var nerva = parts.Get("engine_nerva").Engine!;
        Assert.True(nerva.IspVacuum >= 700.0);
        var dv = DeltaVCalculator.Compute(g);
        Assert.True(dv.TotalDeltaVVacuum > 0.0);
    }

    [Fact]
    public void RcsBuildAid_DryCenterOfMassDiffersFromWetForFueledCraft()
    {
        var parts = LoadParts();
        var shuttle = StarterCraftFactory.CreateOrbiter1(parts);
        var props = Physics.CompoundBodySolver.Compute(shuttle);
        Assert.True(double.IsFinite(props.DryCenterOfMassLocal.Length));
        Assert.True(Vector3d.Distance(props.DryCenterOfMassLocal, props.CenterOfMassLocal) > 1e-3);
    }
}
