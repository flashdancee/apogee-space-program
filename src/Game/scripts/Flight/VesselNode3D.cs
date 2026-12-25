using Apogee.Game.Bridge;
using Apogee.Game.Visuals;
using Apogee.SimCore.Math;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Single compound Jolt RigidBody3D representing a complete contiguous spacecraft (or detached booster stage).
/// Dynamically syncs compound mass, Center of Mass, and Parallel Axis Theorem inertia tensor from SimCore,
/// eliminating KSP 1/2 spring-joint rocket wobble while driving engine plumes, gimbals, canopies, legs, and thermal glow.
/// </summary>
public partial class VesselNode3D : RigidBody3D
{
    public VesselGraph Graph { get; private set; } = null!;
    public CompoundMassProperties MassProps { get; private set; }

    private Node3D _visualContainer = null!;
    private readonly Dictionary<string, PartMeshFactory.PartVisualHandles> _partVisuals = new();

    public void Initialize(VesselGraph graph)
    {
        Graph = graph;
        GravityScale = 0.0f;
        LinearDamp = 0.0f;
        AngularDamp = 0.0f;
        CanSleep = false;
        CenterOfMassMode = CenterOfMassModeEnum.Custom;

        RebuildCompoundBody();
    }

    /// <summary>
    /// Rebuilds all visual meshes and Jolt compound CollisionShape3Ds after staging or part destruction.
    /// </summary>
    public void RebuildCompoundBody()
    {
        foreach (Node child in GetChildren())
            child.QueueFree();
        _partVisuals.Clear();

        _visualContainer = new Node3D { Name = "PartsVisual" };
        AddChild(_visualContainer);

        foreach (var part in Graph.Parts)
        {
            var handles = PartMeshFactory.BuildPartVisual(part, includeFlightFx: true);
            _visualContainer.AddChild(handles.Root);
            _partVisuals[part.InstanceId] = handles;

            var col = PartMeshFactory.BuildCollisionShape(part);
            AddChild(col);
        }

        SyncMassProperties();
    }

    public void SyncMassProperties()
    {
        MassProps = CompoundBodySolver.Compute(Graph);
        Mass = (float)System.Math.Max(1.0, MassProps.TotalMassKg);
        CenterOfMass = MassProps.CenterOfMassLocal.ToGodot();

        var diag = MassProps.InertiaTensorLocal.Diagonal;
        Inertia = new Vector3(
            (float)System.Math.Max(20.0, diag.X),
            (float)System.Math.Max(20.0, diag.Y),
            (float)System.Math.Max(20.0, diag.Z));
    }

    /// <summary>
    /// Updates engine plumes (expanding in vacuum!), gimbal visual angle, parachute canopies,
    /// landing leg extension, and blackbody reentry thermal glow across every part.
    /// </summary>
    public void UpdatePartVisuals(double pressureAtm, Vector3d controlCmdLocal, bool landingLegsDeployed, float dt, bool rcsFiring = false)
    {
        float vacFactor = (float)System.Math.Clamp(1.0 - pressureAtm, 0.0, 1.0);

        foreach (var part in Graph.Parts)
        {
            if (!_partVisuals.TryGetValue(part.InstanceId, out var h))
                continue;

            // 0. RCS cold-gas thruster puffs
            if (h.RcsPuffRoot is not null)
                h.RcsPuffRoot.Visible = rcsFiring;

            // 1. Engine exhaust plume & gimbal deflection
            if (h.PlumeMesh is not null && h.PlumeMaterial is not null)
            {
                float thr = (float)part.CurrentThrottleFraction;
                bool active = part.IsEngineActive && thr > 0.01f;
                h.PlumeMesh.Visible = active;
                if (active)
                {
                    h.PlumeMaterial.SetShaderParameter("throttle", thr);
                    h.PlumeMaterial.SetShaderParameter("vacuum_factor", vacFactor);
                }
            }

            if (h.EngineBellPivot is not null && part.Definition.Engine is { GimbalRangeDeg: > 0 } eng)
            {
                float maxRad = Mathf.DegToRad((float)eng.GimbalRangeDeg) * 2.0f; // Slightly exaggerated visually for clear feedback
                float targetPitch = (float)controlCmdLocal.X * maxRad;
                float targetYaw = (float)controlCmdLocal.Z * maxRad;
                h.EngineBellPivot.Rotation = h.EngineBellPivot.Rotation.Lerp(new Vector3(targetPitch, 0, targetYaw), Mathf.Clamp(dt * 12f, 0f, 1f));
            }

            // 2. Parachute canopy inflation animation
            if (h.ParachuteCanopy is not null)
            {
                bool deployed = part.ParachuteState is ParachuteState.SemiDeployed or ParachuteState.FullyDeployed;
                h.ParachuteCanopy.Visible = deployed;
                if (deployed)
                {
                    float frac = (float)System.Math.Max(0.15, part.ParachuteDeployFraction);
                    float widthScale = part.ParachuteState == ParachuteState.FullyDeployed ? (0.35f + 0.85f * frac) : 0.35f;
                    h.ParachuteCanopy.Scale = new Vector3(widthScale, 0.5f + 0.5f * frac, widthScale);
                }
            }

            // 3. Landing leg deploy animation
            if (h.LandingLegArm is not null)
            {
                part.LandingLegsDeployed = landingLegsDeployed;
                float targetRotZ = landingLegsDeployed ? -0.45f : 0.08f;
                Vector3 r = h.LandingLegArm.Rotation;
                h.LandingLegArm.Rotation = new Vector3(r.X, r.Y, Mathf.Lerp(r.Z, targetRotZ, Mathf.Clamp(dt * 6f, 0f, 1f)));
            }

            // 4. Thermal blackbody reentry glow
            float heatFrac = (float)System.Math.Clamp((part.TemperatureK - 600.0) / System.Math.Max(200.0, part.Definition.MaxTempK - 600.0), 0.0, 1.0);
            foreach (var mat in h.BodyMaterials)
            {
                if (heatFrac > 0.02f)
                {
                    mat.EmissionEnabled = true;
                    mat.Emission = new Color(1.0f, 0.35f * (1.0f - heatFrac * 0.4f), 0.06f);
                    mat.EmissionEnergyMultiplier = heatFrac * 2.8f;
                }
                else if (mat.EmissionEnabled)
                {
                    mat.EmissionEnabled = false;
                }
            }
        }
    }
}
