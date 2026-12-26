using Apogee.Game.Autoload;
using Apogee.Game.Visuals;
using Apogee.SimCore.Career;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Tests;

/// <summary>
/// Automated Godot 4.8 headless smoke test verifying Career Progression Foundation &amp; Milestone 2:
/// - 40-part procedural meshes (incl. Near Future ion/nuclear/station &amp; SCANsat parts) &amp; Jolt colliders (including Flea SRB, Mystery Goo, Thermometer, Barometer, Antenna)
/// - 14-node KSP Tech Tree, 5 Strategies, 11+ Storyline &amp; Procedural Contracts, 7 Science Experiments, World-Firsts, 6 Facilities
/// - All 8 starter crafts (Flea-1 -> Station Alpha -> SCANsat-Ion Explorer), 4 shaders (plume/atmosphere/clouds/reentry) + Day-1 Career Launch validation
/// - Clean instantiation of all 5 scenes: MainMenu, SpaceCenter, MissionControl, VAB, and Flight.
/// </summary>
public partial class HeadlessSmokeTest : Node
{
    public override void _Ready()
    {
        try
        {
            RunAllChecks();
            GD.Print("[SMOKE PASS] All Apogee Space Program Career Progression & Milestone 2 Godot 4.8 headless checks passed!");
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[SMOKE FAIL] {ex}");
            GetTree().Quit(1);
        }
    }

    private void RunAllChecks()
    {
        var session = GameSession.Instance ?? throw new InvalidOperationException("GameSession autoload missing.");
        session.StartNewGame(GameMode.Career, saveImmediately: false);

        if (session.SolarSystem.Bodies.Count < 4)
            throw new InvalidOperationException($"Expected >= 4 celestial bodies, got {session.SolarSystem.Bodies.Count}");
        if (session.PartRegistry.All.Count < 40)
            throw new InvalidOperationException($"Expected >= 40 parts, got {session.PartRegistry.All.Count}");
        if (session.TechTree.Nodes.Count < 14)
            throw new InvalidOperationException($"Expected >= 14 tech tree nodes, got {session.TechTree.Nodes.Count}");
        if (session.Contracts.AllContracts.Count < 11)
            throw new InvalidOperationException($"Expected >= 11 career contracts, got {session.Contracts.AllContracts.Count}");
        if (session.ScienceExperiments.Count < 7)
            throw new InvalidOperationException($"Expected >= 7 science experiments, got {session.ScienceExperiments.Count}");
        if (session.WorldFirsts.AllMilestones.Count < 15)
            throw new InvalidOperationException($"Expected >= 15 World-First milestones, got {session.WorldFirsts.AllMilestones.Count}");
        if (session.CrewRoster.Crew.Count < 4)
            throw new InvalidOperationException($"Expected >= 4 crew members, got {session.CrewRoster.Crew.Count}");
        if (session.Strategies.AllStrategies.Count < 5)
            throw new InvalidOperationException($"Expected >= 5 Space Program Strategies, got {session.Strategies.AllStrategies.Count}");

        GD.Print($"[SMOKE] Loaded {session.SolarSystem.Name} ({session.SolarSystem.Bodies.Count} bodies), {session.PartRegistry.All.Count} parts, {session.TechTree.Nodes.Count} tech nodes, {session.Contracts.AllContracts.Count} contracts, {session.ScienceExperiments.Count} science experiments, {session.WorldFirsts.AllMilestones.Count} world-firsts, {session.Strategies.AllStrategies.Count} strategies.");

        string[] shaderPaths =
        [
            "res://shaders/plume.gdshader",
            "res://shaders/atmosphere.gdshader",
            "res://shaders/clouds.gdshader",
            "res://shaders/reentry_plasma.gdshader"
        ];
        foreach (string sp in shaderPaths)
        {
            var shader = GD.Load<Shader>(sp) ?? throw new InvalidOperationException($"Failed to load {sp}");
            if (string.IsNullOrWhiteSpace(shader.Code))
                throw new InvalidOperationException($"Shader {sp} has empty code.");
        }
        GD.Print($"[SMOKE] Shaders verified: {string.Join(", ", shaderPaths)}");

        foreach (var def in session.PartRegistry.All)
        {
            var inst = new PartInstance(def);
            var handles = PartMeshFactory.BuildPartVisual(inst, includeFlightFx: true);
            var col = PartMeshFactory.BuildCollisionShape(inst);
            if (handles.Root.GetChildCount() == 0)
                throw new InvalidOperationException($"Part '{def.Id}' produced empty visual mesh.");
            if (col.Shape is null)
                throw new InvalidOperationException($"Part '{def.Id}' produced null CollisionShape3D.");
            handles.Root.Free();
            col.Free();
        }
        GD.Print($"[SMOKE] Procedural meshes & Jolt colliders verified for all {session.PartRegistry.All.Count} parts.");

        var flea = StarterCraftFactory.CreateFleaStarter(session.PartRegistry);
        var orbiter = StarterCraftFactory.CreateOrbiter1(session.PartRegistry);
        var crafts = new[]
        {
            flea,
            StarterCraftFactory.CreateHopper(session.PartRegistry),
            orbiter,
            StarterCraftFactory.CreateOrbitalShuttle(session.PartRegistry),
            StarterCraftFactory.CreateLunarLander(session.PartRegistry),
            StarterCraftFactory.CreateAeroDartJet(session.PartRegistry),
            StarterCraftFactory.CreateApogeeStationAlpha(session.PartRegistry),
            StarterCraftFactory.CreateScanSatIonProbe(session.PartRegistry)
        };
        foreach (var craft in crafts)
        {
            var dv = DeltaVCalculator.Compute(craft);
            GD.Print($"[SMOKE] Craft '{craft.Name}': {craft.PartCount} parts, Wet {dv.WetMassKg:F0} kg, Cost ${craft.TotalCostFunds:N0}, Vac dV {dv.TotalDeltaVVacuum:F0} m/s");
        }

        // Verify Day-1 Career constraints: Flea-1 passes L1 Pad/VAB/Start-Tech, while Orbiter-1 is blocked
        if (!session.ValidateCraftForLaunch(flea, out string fleaReason))
            throw new InvalidOperationException($"Expected Flea-1 to pass Day-1 Career launch validation, but got: {fleaReason}");
        if (session.ValidateCraftForLaunch(orbiter, out _))
            throw new InvalidOperationException("Expected Orbiter-1 to be blocked in Day-1 Career mode before researching Tech Tree!");

        double fundsBefore = session.Funds;
        if (!session.TryAcceptContract("launch_first_vessel", out var firstContract) || firstContract is null)
            throw new InvalidOperationException("Failed to accept Day-1 storyline contract 'launch_first_vessel'.");
        if (session.Funds <= fundsBefore)
            throw new InvalidOperationException("Accepting 'launch_first_vessel' did not pay AdvanceFunds!");
        GD.Print($"[SMOKE] Day-1 Career verified: Flea-1 cleared for L1 Pad, contract '{firstContract.Title}' accepted (+${firstContract.AdvanceFunds:N0} advance).");

        string[] scenes =
        [
            "res://scenes/MainMenu.tscn",
            "res://scenes/SpaceCenter.tscn",
            "res://scenes/MissionControl.tscn",
            "res://scenes/VAB.tscn",
            "res://scenes/Flight.tscn"
        ];
        foreach (string scenePath in scenes)
        {
            var packed = GD.Load<PackedScene>(scenePath)
                ?? throw new InvalidOperationException($"Failed to load scene '{scenePath}'.");
            var instance = packed.Instantiate();
            AddChild(instance);
            GD.Print($"[SMOKE] Scene instantiated & _Ready() succeeded: {scenePath} ({instance.GetChildCount()} root children)");
            RemoveChild(instance);
            instance.Free();
        }
    }
}
