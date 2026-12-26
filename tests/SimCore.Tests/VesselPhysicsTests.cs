using Apogee.SimCore.Celestial;
using Apogee.SimCore.Control;
using Apogee.SimCore.Math;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Xunit;

namespace Apogee.SimCore.Tests;

public sealed class VesselPhysicsTests
{
    private static PartRegistry LoadStarterParts()
    {
        // Locate src/Game/data/parts relative to repo root
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !Directory.Exists(Path.Combine(dir, "src", "Game", "data", "parts")))
            dir = Path.GetDirectoryName(dir) ?? "";

        string partsPath = Path.Combine(dir, "src", "Game", "data", "parts");
        Assert.True(Directory.Exists(partsPath), $"Could not locate parts directory from {AppContext.BaseDirectory}");
        return PartRegistry.LoadFromDirectory(partsPath);
    }

    [Fact]
    public void PartRegistry_LoadsAll19StarterParts()
    {
        var reg = LoadStarterParts();
        Assert.True(reg.All.Count >= 19, $"Expected at least 19 starter parts, found {reg.All.Count}");
        Assert.NotNull(reg.Get("pod_mk1"));
        Assert.NotNull(reg.Get("engine_terrier"));
        Assert.NotNull(reg.Get("heatshield_125"));
        Assert.NotNull(reg.Get("chute_mk1"));
    }

    [Fact]
    public void DeltaVCalculator_MatchesAnalyticalTsiolkovskyEquation()
    {
        var reg = LoadStarterParts();
        var g = new VesselGraph { Name = "Tsiolkovsky Test" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { StageIndex = 0 };
        g.AddPart(pod);
        var tank = g.AttachStackBelow(pod, reg.Get("tank_fl400"), stageIndex: 0);
        var eng = g.AttachStackBelow(tank, reg.Get("engine_terrier"), stageIndex: 0);

        double m0 = g.Parts.Sum(p => p.TotalMassKg);
        double mf = g.Parts.Sum(p => p.Definition.DryMassKg);
        double ispVac = eng.Definition.Engine!.IspVacuum;
        double analyticalDv = ispVac * AstroConstants.StandardGravity * System.Math.Log(m0 / mf);

        var report = DeltaVCalculator.Compute(g);
        Assert.InRange(report.TotalDeltaVVacuum, analyticalDv * 0.99, analyticalDv * 1.01);
    }

    [Fact]
    public void StarterCrafts_MeetMissionDeltaVAndTwrBudgets()
    {
        var reg = LoadStarterParts();

        var hopper = StarterCraftFactory.CreateHopper(reg);
        var hopperDv = DeltaVCalculator.Compute(hopper);
        Assert.True(hopperDv.TotalDeltaVVacuum > 1_200.0, $"Hopper dV too low: {hopperDv.TotalDeltaVVacuum}");
        Assert.True(hopperDv.Stages[0].TwrSeaLevel > 1.5, $"Hopper liftoff TWR too low: {hopperDv.Stages[0].TwrSeaLevel}");

        var orbiter = StarterCraftFactory.CreateOrbiter1(reg);
        var orbiterDv = DeltaVCalculator.Compute(orbiter);
        Assert.True(orbiterDv.TotalDeltaVVacuum > 4_000.0, $"Orbiter-1 dV too low: {orbiterDv.TotalDeltaVVacuum}");
        Assert.True(orbiterDv.Stages[0].TwrSeaLevel > 1.35, $"Orbiter-1 liftoff TWR too low: {orbiterDv.Stages[0].TwrSeaLevel}");

        var lander = StarterCraftFactory.CreateLunarLander(reg);
        var landerDv = DeltaVCalculator.Compute(lander);
        Assert.True(landerDv.TotalDeltaVVacuum > 5_500.0, $"Lunar Lander dV too low: {landerDv.TotalDeltaVVacuum}");
        Assert.True(landerDv.Stages[0].TwrSeaLevel > 1.3, $"Lunar Lander liftoff TWR too low: {landerDv.Stages[0].TwrSeaLevel}");
    }

    [Fact]
    public void FuelCrossfeed_BlockedAcrossStackDecoupler_AndStagingSplitsCleanly()
    {
        var reg = LoadStarterParts();
        var g = new VesselGraph { Name = "Two Stage" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { StageIndex = 0 };
        g.AddPart(pod);
        var upperTank = g.AttachStackBelow(pod, reg.Get("tank_fl100"), stageIndex: 0);
        var upperEng = g.AttachStackBelow(upperTank, reg.Get("engine_terrier"), stageIndex: 0);
        var dec = g.AttachStackBelow(upperEng, reg.Get("decoupler_stack_125"), stageIndex: 0);
        var lowerTank = g.AttachStackBelow(dec, reg.Get("tank_fl400"), stageIndex: 1);
        var lowerEng = g.AttachStackBelow(lowerTank, reg.Get("engine_swivel"), stageIndex: 1);

        // Connected fuel set for lower engine must NOT include upper tank
        var lowerConnected = g.GetFuelConnectedParts(lowerEng);
        Assert.Contains(lowerTank, lowerConnected);
        Assert.DoesNotContain(upperTank, lowerConnected);

        int countBefore = g.PartCount;
        double massBefore = g.Parts.Sum(p => p.TotalMassKg);

        // Fire Stage 0 decoupler
        var detached = g.ActivateStage(0);
        Assert.Single(detached);
        var debris = detached[0].DetachedVessel;

        Assert.Equal(countBefore, g.PartCount + debris.PartCount);
        Assert.True(System.Math.Abs(massBefore - (g.Parts.Sum(p => p.TotalMassKg) + debris.Parts.Sum(p => p.TotalMassKg))) < 1e-6);
        Assert.True(g.HasCommandControl);
        Assert.False(debris.HasCommandControl);
    }

    [Fact]
    public void CompoundBodySolver_FollowsParallelAxisTheorem()
    {
        var reg = LoadStarterParts();
        var g = new VesselGraph { Name = "Inertia Test" };
        var tankDef = reg.Get("tank_fl400");

        // Two identical tanks symmetric at y = +d and y = -d around CoM = (0, 0, 0)
        const double d = 3.0;
        var t1 = new PartInstance(tankDef) { LocalPosition = new Vector3d(0, d, 0) };
        g.AddPart(t1);
        var t2 = new PartInstance(tankDef)
        {
            ParentInstanceId = t1.InstanceId,
            AttachmentMode = AttachmentMode.StackBottom,
            LocalPosition = new Vector3d(0, -d, 0)
        };
        g.AddPart(t2);

        var props = CompoundBodySolver.Compute(g);
        Assert.True(props.CenterOfMassLocal.Length < 1e-9);

        double m = tankDef.WetMassKg;
        double r = tankDef.RadiusMeters;
        double h = tankDef.HeightMeters;
        double singleIxz = (1.0 / 12.0) * m * (3.0 * r * r + h * h);
        double expectedIxx = 2.0 * (singleIxz + m * d * d);

        Assert.InRange(props.InertiaTensorLocal.M00, expectedIxx * 0.9999, expectedIxx * 1.0001);
        Assert.InRange(props.InertiaTensorLocal.M22, expectedIxx * 0.9999, expectedIxx * 1.0001);
    }

    [Fact]
    public void ParachuteAndHeatShield_SurviveReentryAndReachSafeTerminalVelocity()
    {
        var reg = LoadStarterParts();
        var system = SolarSystem.CreateDefaultStarterSystem();
        var atmo = system.Homeworld.Atmosphere;

        // Capsule + Chute + Ablative Heat Shield
        var podVessel = new VesselGraph { Name = "Reentry Pod" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { StageIndex = 0 };
        podVessel.AddPart(pod);
        var chute = podVessel.AttachStackAbove(pod, reg.Get("chute_mk1"), stageIndex: 0);
        var shield = podVessel.AttachStackBelow(pod, reg.Get("heatshield_125"), stageIndex: 0);

        double initialAblator = shield.GetResource("Ablator");
        var massProps = CompoundBodySolver.Compute(podVessel);

        // Simulate 25 seconds of peak reentry at 24 km altitude, 2,200 m/s, heat shield facing retrograde
        // Velocity along -Y, nose pointing +Y => retrograde alignment = +1.0!
        Vector3d reentryVel = new(0.0, -2200.0, 0.0);
        for (int i = 0; i < 250; i++)
        {
            var res = AeroThermalModel.Step(
                podVessel, massProps, atmo,
                altitudeAslMeters: 24_000.0,
                altitudeAglMeters: 24_000.0,
                vesselVelocityAirRelWorld: reentryVel,
                vesselOrientationWorld: Quaterniond.Identity,
                dt: 0.1);
            Assert.Empty(res.OverheatedPartIds);
        }
        Assert.True(shield.GetResource("Ablator") < initialAblator, "Heat shield should consume ablator during reentry");

        // Now arm parachute and check terminal velocity near sea level (300 m AGL)
        chute.ParachuteState = ParachuteState.Armed;
        double vy = -120.0;
        for (int i = 0; i < 200; i++)
        {
            massProps = CompoundBodySolver.Compute(podVessel);
            var res = AeroThermalModel.Step(
                podVessel, massProps, atmo,
                altitudeAslMeters: 300.0,
                altitudeAglMeters: 300.0,
                vesselVelocityAirRelWorld: new Vector3d(0, vy, 0),
                vesselOrientationWorld: Quaterniond.Identity,
                dt: 0.1);
            double ay = -9.81 + res.NetForceWorld.Y / massProps.TotalMassKg;
            vy += ay * 0.1;
        }
        Assert.Equal(ParachuteState.FullyDeployed, chute.ParachuteState);
        Assert.InRange(System.Math.Abs(vy), 3.0, 9.5); // Safe splashdown/touchdown speed!

        // Verify an unshielded probe burns up during sustained hot reentry
        var probeVessel = new VesselGraph { Name = "Unshielded Probe" };
        probeVessel.AddPart(new PartInstance(reg.Get("probe_octo")));
        var probeProps = CompoundBodySolver.Compute(probeVessel);
        bool burnedUp = false;
        for (int i = 0; i < 600; i++)
        {
            var res = AeroThermalModel.Step(
                probeVessel, probeProps, atmo,
                altitudeAslMeters: 22_000.0,
                altitudeAglMeters: 22_000.0,
                vesselVelocityAirRelWorld: new Vector3d(0, -2400.0, 0),
                vesselOrientationWorld: Quaterniond.Identity,
                dt: 0.1);
            if (res.OverheatedPartIds.Count > 0)
            {
                burnedUp = true;
                break;
            }
        }
        Assert.True(burnedUp, "Unshielded probe should overheat during 2,400 m/s low-altitude reentry");
    }

    [Fact]
    public void CraftBlueprint_JsonRoundtripPreservesPartsAndStages()
    {
        var reg = LoadStarterParts();
        var original = StarterCraftFactory.CreateLunarLander(reg);
        string json = original.SerializeToJson();
        var loaded = VesselGraph.DeserializeFromJson(json, reg);

        Assert.Equal(original.Name, loaded.Name);
        Assert.Equal(original.PartCount, loaded.PartCount);
        Assert.Equal(original.MaxStageIndex, loaded.MaxStageIndex);

        var dvOrig = DeltaVCalculator.Compute(original);
        var dvLoaded = DeltaVCalculator.Compute(loaded);
        Assert.InRange(dvLoaded.TotalDeltaVVacuum, dvOrig.TotalDeltaVVacuum - 1.0, dvOrig.TotalDeltaVVacuum + 1.0);
    }

    [Fact]
    public void SasController_SteersNoseTowardProgradeTarget()
    {
        var sas = new SasController();
        sas.SetMode(SasMode.Prograde, Quaterniond.Identity);

        // Rocket nose points +Y, prograde target is tilted toward +X (90 deg pitch over)
        Vector3d cmd = sas.ComputeTorqueCommand(
            currentOrientation: Quaterniond.Identity,
            angularVelocityWorld: Vector3d.Zero,
            pilotInputLocal: Vector3d.Zero,
            targetNoseDirectionWorld: Vector3d.UnitX,
            inertiaDiagonalLocal: new Vector3d(4000, 1000, 4000),
            availableControlTorqueNm: 5000.0);

        // Right-hand rule: rotating +Y toward +X requires negative Z torque!
        Assert.True(cmd.Z < -0.5, $"Expected negative Z torque command to pitch +Y toward +X, got {cmd}");
    }

    [Fact]
    public void ScienceLedger_AwardsUniqueReportsWithBodyMultipliers()
    {
        var reg = LoadStarterParts();
        var system = SolarSystem.CreateDefaultStarterSystem();
        var selene = system.GetBody("selene");
        var lander = StarterCraftFactory.CreateLunarLander(reg);

        var ledger = new ScienceLedger();
        var r1 = ledger.CollectExperiment("telemetry_scan", "Gravimetric Scan", 20.0, selene, FlightSituation.SurfaceLanded, lander, requiresScienceBay: true);
        Assert.NotNull(r1);
        Assert.Equal(80.0, r1.SciencePoints); // 20 * 4.0 Selene surface multiplier

        // Duplicate report in same body/situation yields null
        var dup = ledger.CollectExperiment("telemetry_scan", "Gravimetric Scan", 20.0, selene, FlightSituation.SurfaceLanded, lander, requiresScienceBay: true);
        Assert.Null(dup);
        Assert.Equal(80.0, ledger.TotalScience);
    }
}
