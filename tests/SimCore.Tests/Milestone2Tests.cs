using Apogee.SimCore.Career;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Crew;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Vessel;
using Xunit;

namespace Apogee.SimCore.Tests;

public sealed class Milestone2Tests
{
    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !Directory.Exists(Path.Combine(dir, "src", "Game", "data")))
            dir = Path.GetDirectoryName(dir) ?? "";
        return dir;
    }

    private static PartRegistry LoadAllParts() =>
        PartRegistry.LoadFromDirectory(Path.Combine(FindRepoRoot(), "src", "Game", "data", "parts"));

    [Fact]
    public void PartRegistry_LoadsAll27PartsAcrossMultipleJsonPacks()
    {
        var reg = LoadAllParts();
        Assert.True(reg.All.Count >= 27, $"Expected >= 27 parts across starter + milestone2 packs, got {reg.All.Count}");
        Assert.NotNull(reg.Get("rcs_quad_block").Rcs);
        Assert.NotNull(reg.Get("docking_port_jr").DockingPort);
        Assert.NotNull(reg.Get("wing_delta").Wing);
        Assert.NotNull(reg.Get("elevon_control").Wing);
        Assert.True(reg.Get("jet_whiplash").Engine!.RequiresIntakeAir);
        Assert.NotNull(reg.Get("air_intake").AirIntake);
        Assert.True(reg.Get("wheel_gear").IsLandingGear);
    }

    [Fact]
    public void RcsThrusters_ConsumeMonoPropellantVesselWide()
    {
        var reg = LoadAllParts();
        var shuttle = StarterCraftFactory.CreateOrbitalShuttle(reg);
        double monoBefore = shuttle.Parts.Sum(p => p.GetResource("MonoPropellant"));
        Assert.True(monoBefore >= 600.0);
        Assert.True(shuttle.HasRcsThrusters);

        bool fired = shuttle.TryConsumeRcsPropellant(3200.0, dt: 1.0, out double frac);
        Assert.True(fired);
        Assert.Equal(1.0, frac, 4);

        double monoAfter = shuttle.Parts.Sum(p => p.GetResource("MonoPropellant"));
        Assert.True(monoAfter < monoBefore);
    }

    [Fact]
    public void DockingSystem_EvaluatesRendezvous_MagneticCapture_AndCleanDockUndockRoundtrip()
    {
        var reg = LoadAllParts();
        var shuttle = StarterCraftFactory.CreateOrbitalShuttle(reg);
        var station = StarterCraftFactory.CreateApogeeStationAlpha(reg);

        int shuttleCount = shuttle.PartCount;
        int stationCount = station.PartCount;
        double totalMassBefore = shuttle.Parts.Sum(p => p.TotalMassKg) + station.Parts.Sum(p => p.TotalMassKg);

        // Place station 2.0 m ahead along +Y, oriented upside-down (180 deg around X) so top ports face nose-to-nose!
        var activePort = shuttle.Parts.First(p => p.Definition.DockingPort is not null);
        var targetPort = station.Parts.First(p => p.Definition.DockingPort is not null);

        Quaterniond activeOri = Quaterniond.Identity;
        Quaterniond targetOri = Quaterniond.FromAxisAngle(Vector3d.UnitX, System.Math.PI);

        // Compute exact target position so ports are 0.55 m apart face-to-face
        Vector3d activePortWorld = activePort.LocalPosition;
        Vector3d targetPortOffsetWorld = targetOri.Rotate(targetPort.LocalPosition);
        Vector3d targetPos = activePortWorld + new Vector3d(0, 0.55, 0) - targetPortOffsetWorld;

        var telem = DockingSystem.Evaluate(
            shuttle, Vector3d.Zero, new Vector3d(0, 0.4, 0), activeOri,
            station, targetPos, Vector3d.Zero, targetOri);

        Assert.True(telem.PortsCompatible);
        Assert.True(telem.WithinMagneticCapture, $"Expected within magnetic capture (dist={telem.DistanceMeters:F2}, align={telem.PortAlignmentAngleDeg:F1})");
        Assert.True(telem.ReadyToHardDock);
        Assert.True(telem.PortAlignmentAngleDeg < 1.0);

        Vector3d magForce = DockingSystem.ComputeMagneticCaptureForce(telem);
        Assert.True(magForce.Y > 100.0, "Magnetic capture force should pull craft toward facing port");

        // Perform hard dock compound graph merge
        bool docked = shuttle.DockWith(station, telem.ActivePortId!, telem.TargetPortId!);
        Assert.True(docked);
        Assert.True(shuttle.HasDockedConnection);
        Assert.Equal(shuttleCount + stationCount, shuttle.PartCount);
        Assert.InRange(shuttle.Parts.Sum(p => p.TotalMassKg), totalMassBefore - 1e-4, totalMassBefore + 1e-4);

        // Perform clean UndockPort() separation
        var undocked = shuttle.UndockPort(telem.ActivePortId!);
        Assert.NotNull(undocked);
        Assert.False(shuttle.HasDockedConnection);
        Assert.Equal(shuttleCount, shuttle.PartCount);
        Assert.Equal(stationCount, undocked!.PartCount);
    }

    [Fact]
    public void SpaceplaneWingsAndJetEngine_GenerateAirfoilLift_AndFlameOutInVacuum()
    {
        var reg = LoadAllParts();
        var jet = StarterCraftFactory.CreateAeroDartJet(reg);
        var atmo = SolarSystem.CreateDefaultStarterSystem().Homeworld.Atmosphere;

        Assert.True(jet.IsSpaceplane);
        Assert.True(jet.HasAirIntake);

        var jetEngine = jet.Parts.First(p => p.Definition.Engine?.RequiresIntakeAir == true);
        jetEngine.IsEngineActive = true;

        // Sea level: jet consumes LiquidFuel (NOT Oxidizer) and produces thrust
        double oxBefore = jet.Parts.Sum(p => p.GetResource("Oxidizer"));
        bool seaLevelFire = jet.TryConsumeEnginePropellant(jetEngine, 1.0, 1.0, out double slFrac, pressureAtm: 1.0);
        Assert.True(seaLevelFire && slFrac > 0.99);
        Assert.Equal(oxBefore, jet.Parts.Sum(p => p.GetResource("Oxidizer")));
        Assert.True(jetEngine.Definition.Engine!.GetThrustNewtonsAtPressure(1.0, mach: 0.5) > 100_000.0);

        // Vacuum / high upper atmosphere: jet flames out cleanly
        bool vacFire = jet.TryConsumeEnginePropellant(jetEngine, 1.0, 1.0, out _, pressureAtm: 0.005);
        Assert.False(vacFire);
        Assert.Equal(0.0, jetEngine.Definition.Engine!.GetThrustNewtonsAtPressure(0.005, mach: 1.0));

        // Lifting wings flying horizontally at 140 m/s with 6 deg pitch-up generate upward lift exceeding aircraft weight!
        // Nose along +Y, dorsal along +Z: orient craft nose along +X (runway), dorsal along +Y (sky)
        Quaterniond levelFlight = Quaterniond.FromBasis(Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY);
        Quaterniond pitchedUp = Quaterniond.FromAxisAngle(Vector3d.UnitZ, 8.0 * AstroConstants.DegToRad) * levelFlight;
        var massProps = CompoundBodySolver.Compute(jet);

        var aero = AeroThermalModel.Step(
            jet, massProps, atmo,
            altitudeAslMeters: 200.0,
            altitudeAglMeters: 200.0,
            vesselVelocityAirRelWorld: new Vector3d(140.0, 0.0, 0.0),
            vesselOrientationWorld: pitchedUp,
            dt: 0.02,
            controlSurfaceInputLocal: new Vector3d(0.5, 0.0, 0.0));

        double weightN = massProps.TotalMassKg * 9.81;
        Assert.True(aero.NetForceWorld.Y > weightN, $"Expected positive wing lift > weight ({weightN:F0} N), got {aero.NetForceWorld.Y:F0} N");
    }

    [Fact]
    public void TechTreeAndContracts_TrackCareerProgressionAndUnlocks()
    {
        string careerDir = Path.Combine(FindRepoRoot(), "src", "Game", "data", "career");
        var tree = TechTree.LoadFromFile(Path.Combine(careerDir, "tech_tree.json"));
        var contracts = ContractManager.LoadFromFile(Path.Combine(careerDir, "contracts.json"));

        // Starter node unlocked; heavy_rocketry locked in Career, unlocked in Sandbox
        Assert.True(tree.IsPartUnlocked("pod_mk1", sandboxMode: false));
        Assert.True(tree.IsPartUnlocked("srb_flea", sandboxMode: false));
        Assert.False(tree.IsPartUnlocked("engine_mainsail", sandboxMode: false));
        Assert.True(tree.IsPartUnlocked("engine_mainsail", sandboxMode: true));

        // Unlock basic_rocketry (5 science)
        double sci = 12.0;
        Assert.True(tree.TryUnlockNode("basic_rocketry", ref sci));
        Assert.Equal(7.0, sci, 3);
        Assert.True(tree.IsPartUnlocked("engine_swivel", sandboxMode: false));

        // Cannot skip prerequisites to heavy_rocketry
        double bigSci = 500.0;
        Assert.False(tree.TryUnlockNode("heavy_rocketry", ref bigSci));

        // Accept first storyline contract ("Launch our first vessel! Reach 1,000 m") with Advance payout
        double funds = 25_000.0;
        Assert.True(contracts.TryAcceptContract("launch_first_vessel", maxActiveSlots: 3, ref funds, out var acc));
        Assert.NotNull(acc);
        Assert.True(funds > 25_000.0, "Accepting contract should pay Advance Funds");

        // Reaching 1,500 m completes launch_first_vessel and makes high_altitude_5km available
        var completed1 = contracts.EvaluateFlight(new FlightContractSnapshot(
            CurrentBodyId: "aurelia", AltitudeAslMeters: 1_500.0, SurfaceSpeedMs: 180.0,
            PeriapsisAltitudeMeters: -500_000.0, ApoapsisAltitudeMeters: 2_000.0,
            IsHyperbolic: false, IsLanded: false, MaxAltitudeMeters: 1_500.0,
            HasDockedThisMission: false, HasGatheredScienceOnBodyThisMission: false,
            ActiveVesselPartIds: new HashSet<string> { "pod_mk1", "srb_flea" },
            BodiesWithPlantedFlags: new HashSet<string>()));

        Assert.Single(completed1);
        Assert.Equal("launch_first_vessel", completed1[0].Id);
        Assert.Contains(contracts.AvailableContracts, c => c.Id == "high_altitude_5km");
    }

    [Fact]
    public void CrewRoster_PlantsPersistentFlagsAndTracksBodies()
    {
        var roster = new CrewRoster();
        var cmdr = roster.GetActiveCommander();
        Assert.Equal(CrewRole.Pilot, cmdr.Role);

        var flag = roster.PlantFlag("selene", "Selene", Vector3d.UnitX, "Apogee I", "One giant leap!", cmdr, ut: 12345.0);
        Assert.Equal("selene", flag.BodyId);
        Assert.Contains("selene", roster.GetBodiesWithFlags());
    }
}
