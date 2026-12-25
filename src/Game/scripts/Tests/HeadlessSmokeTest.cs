using Apogee.Game.Autoload;
using Apogee.Game.Visuals;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Tests;

/// <summary>
/// Automated Godot 4.8 headless smoke test verifying Milestone 1 &amp; Milestone 2 data loading,
/// 27-part procedural meshes &amp; Jolt colliders, TechTree, Contracts, CrewRoster, shaders,
/// all 5 starter crafts + Station Alpha, and clean instantiation of MainMenu, MissionControl, VAB, and Flight scenes.
/// </summary>
public partial class HeadlessSmokeTest : Node
{
    public override void _Ready()
    {
        try
        {
            RunAllChecks();
            GD.Print("[SMOKE PASS] All Apogee Space Program Milestone 2 Godot 4.8 headless checks passed!");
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

        if (session.SolarSystem.Bodies.Count < 4)
            throw new InvalidOperationException($"Expected >= 4 celestial bodies, got {session.SolarSystem.Bodies.Count}");
        if (session.PartRegistry.All.Count < 27)
            throw new InvalidOperationException($"Expected >= 27 parts, got {session.PartRegistry.All.Count}");
        if (session.TechTree.Nodes.Count < 8)
            throw new InvalidOperationException($"Expected >= 8 tech tree nodes, got {session.TechTree.Nodes.Count}");
        if (session.Contracts.AllContracts.Count < 7)
            throw new InvalidOperationException($"Expected >= 7 career contracts, got {session.Contracts.AllContracts.Count}");
        if (session.CrewRoster.Crew.Count < 4)
            throw new InvalidOperationException($"Expected >= 4 crew members, got {session.CrewRoster.Crew.Count}");

        GD.Print($"[SMOKE] Loaded {session.SolarSystem.Name} ({session.SolarSystem.Bodies.Count} bodies), {session.PartRegistry.All.Count} parts, {session.TechTree.Nodes.Count} tech nodes, {session.Contracts.AllContracts.Count} contracts, {session.CrewRoster.Crew.Count} crew.");

        var plumeShader = GD.Load<Shader>("res://shaders/plume.gdshader")
            ?? throw new InvalidOperationException("Failed to load plume.gdshader");
        var atmoShader = GD.Load<Shader>("res://shaders/atmosphere.gdshader")
            ?? throw new InvalidOperationException("Failed to load atmosphere.gdshader");
        GD.Print($"[SMOKE] Shaders verified: {plumeShader.ResourcePath}, {atmoShader.ResourcePath}");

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

        var crafts = new[]
        {
            StarterCraftFactory.CreateHopper(session.PartRegistry),
            StarterCraftFactory.CreateOrbiter1(session.PartRegistry),
            StarterCraftFactory.CreateOrbitalShuttle(session.PartRegistry),
            StarterCraftFactory.CreateLunarLander(session.PartRegistry),
            StarterCraftFactory.CreateAeroDartJet(session.PartRegistry),
            StarterCraftFactory.CreateApogeeStationAlpha(session.PartRegistry)
        };
        foreach (var craft in crafts)
        {
            var dv = DeltaVCalculator.Compute(craft);
            GD.Print($"[SMOKE] Craft '{craft.Name}': {craft.PartCount} parts, Wet {dv.WetMassKg:F0} kg, Cost ${craft.TotalCostFunds:N0}, Vac dV {dv.TotalDeltaVVacuum:F0} m/s");
        }

        string[] scenes =
        [
            "res://scenes/MainMenu.tscn",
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
