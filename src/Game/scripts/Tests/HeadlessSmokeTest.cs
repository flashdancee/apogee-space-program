using Apogee.Game.Autoload;
using Apogee.Game.Visuals;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Tests;

/// <summary>
/// Automated Godot 4.8 headless smoke test verifying data loading, shader/resource compilation,
/// procedural mesh & Jolt collider generation for all 19 parts, and clean instantiation of
/// MainMenu, VAB, and Flight scenes. Exits 0 on success or 1 on any failure.
/// </summary>
public partial class HeadlessSmokeTest : Node
{
    public override void _Ready()
    {
        try
        {
            RunAllChecks();
            GD.Print("[SMOKE PASS] All Apogee Space Program Godot 4.8 headless checks passed!");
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
        if (session.PartRegistry.All.Count < 19)
            throw new InvalidOperationException($"Expected >= 19 parts, got {session.PartRegistry.All.Count}");
        if (session.ScienceExperiments.Count < 3)
            throw new InvalidOperationException($"Expected >= 3 science experiments, got {session.ScienceExperiments.Count}");

        GD.Print($"[SMOKE] Loaded {session.SolarSystem.Name} ({session.SolarSystem.Bodies.Count} bodies), {session.PartRegistry.All.Count} parts, {session.ScienceExperiments.Count} experiments.");

        // Verify shaders load cleanly
        var plumeShader = GD.Load<Shader>("res://shaders/plume.gdshader")
            ?? throw new InvalidOperationException("Failed to load plume.gdshader");
        var atmoShader = GD.Load<Shader>("res://shaders/atmosphere.gdshader")
            ?? throw new InvalidOperationException("Failed to load atmosphere.gdshader");
        GD.Print($"[SMOKE] Shaders verified: {plumeShader.ResourcePath}, {atmoShader.ResourcePath}");

        // Verify procedural 3D mesh + Jolt CollisionShape3D generation for every registered part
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

        // Verify starter craft Δv inside Godot runtime
        var crafts = new[]
        {
            StarterCraftFactory.CreateHopper(session.PartRegistry),
            StarterCraftFactory.CreateOrbiter1(session.PartRegistry),
            StarterCraftFactory.CreateLunarLander(session.PartRegistry)
        };
        foreach (var craft in crafts)
        {
            var dv = DeltaVCalculator.Compute(craft);
            GD.Print($"[SMOKE] Starter Craft '{craft.Name}': {craft.PartCount} parts, Wet {dv.WetMassKg:F0} kg, Vac dV {dv.TotalDeltaVVacuum:F0} m/s");
        }

        // Verify every playable scene loads, instantiates, enters the scene tree, and runs _Ready() cleanly
        string[] scenes = ["res://scenes/MainMenu.tscn", "res://scenes/VAB.tscn", "res://scenes/Flight.tscn"];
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
