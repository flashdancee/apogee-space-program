using Apogee.Game.Bridge;
using Apogee.Game.Visuals;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Crew;
using Apogee.SimCore.Math;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Playable 3D Spacesuited Astronaut EVA Controller supporting:
/// - Surface walking & low-gravity lunar bounding hops (WASD + Space)
/// - 6-DOF Orbital MMU EVA Jetpack with glowing thruster puffs and EVA Propellant gauge (WASD + Shift/Ctrl)
/// - Planting persistent 3D Mission Flags on any planetary surface (F)
/// - Boarding the spacecraft capsule when within 6 m (B)
/// </summary>
public partial class EvaController : Node3D
{
    public Astronaut Astronaut { get; private set; } = null!;
    public Vector3d PositionBodyRel { get; private set; }
    public Vector3d VelocityBodyRel { get; private set; }
    public double EvaPropellant { get; private set; } = 5.0;
    public const double MaxEvaPropellant = 5.0;
    public bool IsJetpackFiring { get; private set; }
    public bool IsSurfaceGrounded { get; private set; }

    private MeshInstance3D _jetpackGlow = null!;
    private double _walkCycle;

    public void SpawnFromVessel(
        Astronaut astronaut,
        Vector3d vesselPosBodyRel,
        Vector3d vesselVelBodyRel,
        Vector3d floatingOriginBodyRel,
        Vector3d offsetDirWorld)
    {
        Astronaut = astronaut;
        Astronaut.IsOnEva = true;
        EvaPropellant = MaxEvaPropellant;
        PositionBodyRel = vesselPosBodyRel + offsetDirWorld.Normalized * 2.4;
        VelocityBodyRel = vesselVelBodyRel;

        BuildAstronautMesh();
        Position = (PositionBodyRel - floatingOriginBodyRel).ToGodot();
        Visible = true;
    }

    private void BuildAstronautMesh()
    {
        foreach (Node c in GetChildren()) c.QueueFree();

        var suitMat = PartMeshFactory.CreateMaterial(new Color(0.94f, 0.95f, 0.97f), 0.1f, 0.55f);
        var accentMat = PartMeshFactory.CreateMaterial(new Color(0.92f, 0.42f, 0.12f), 0.2f, 0.45f);
        var visorMat = PartMeshFactory.CreateMaterial(new Color(0.92f, 0.68f, 0.18f), 0.92f, 0.12f);

        // Torso
        AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = 0.24f, Height = 0.86f },
            MaterialOverride = suitMat,
            Position = new Vector3(0, 0.72f, 0)
        });
        // Helmet & reflective gold visor
        AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.26f, Height = 0.52f },
            MaterialOverride = suitMat,
            Position = new Vector3(0, 1.32f, 0)
        });
        AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.21f, Height = 0.36f },
            MaterialOverride = visorMat,
            Position = new Vector3(0, 1.33f, -0.10f)
        });
        // MMU Backpack
        AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.42f, 0.52f, 0.24f) },
            MaterialOverride = accentMat,
            Position = new Vector3(0, 0.85f, 0.25f)
        });
        // Legs
        AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = 0.10f, Height = 0.56f },
            MaterialOverride = suitMat,
            Position = new Vector3(-0.12f, 0.28f, 0)
        });
        AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = 0.10f, Height = 0.56f },
            MaterialOverride = suitMat,
            Position = new Vector3(0.12f, 0.28f, 0)
        });

        // Glowing cyan jetpack thruster flare
        var glowMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.45f, 0.88f, 1.0f),
            EmissionEnabled = true,
            Emission = new Color(0.45f, 0.92f, 1.0f),
            EmissionEnergyMultiplier = 2.4f,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _jetpackGlow = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.18f, Height = 0.36f },
            MaterialOverride = glowMat,
            Position = new Vector3(0, 0.58f, 0.34f),
            Visible = false
        };
        AddChild(_jetpackGlow);
    }

    public void StepEva(
        CelestialBody body,
        double ut,
        double dt,
        Vector3d floatingOriginBodyRel,
        Vector3 cameraForwardWorld,
        Vector3 cameraRightWorld)
    {
        Vector3d grav = body.GetGravityAcceleration(PositionBodyRel);
        Vector3d up = PositionBodyRel.Normalized;
        Vector3d surfaceVel = body.GetRotatingFrameVelocity(PositionBodyRel);

        // Flatten camera basis onto local horizon plane
        Vector3d fwd = Vector3d.ProjectOnPlane(cameraForwardWorld.ToSim(), up).Normalized;
        if (fwd.LengthSquared < 0.25) fwd = CelestialBody.GetLocalSurfaceFrame(PositionBodyRel).North;
        Vector3d right = Vector3d.ProjectOnPlane(cameraRightWorld.ToSim(), up).Normalized;
        if (right.LengthSquared < 0.25) right = CelestialBody.GetLocalSurfaceFrame(PositionBodyRel).East;

        double moveFwd = (Input.IsKeyPressed(Key.W) ? 1.0 : 0.0) - (Input.IsKeyPressed(Key.S) ? 1.0 : 0.0);
        double moveRight = (Input.IsKeyPressed(Key.D) ? 1.0 : 0.0) - (Input.IsKeyPressed(Key.A) ? 1.0 : 0.0);
        double jetUp = (Input.IsKeyPressed(Key.Shift) ? 1.0 : 0.0) - (Input.IsKeyPressed(Key.Ctrl) ? 1.0 : 0.0);
        bool jump = Input.IsKeyPressed(Key.Space);

        double terrainRadius = body.GetSurfaceRadiusAt(body.RotateToBodyFixed(up, ut));
        double agl = PositionBodyRel.Length - terrainRadius;
        IsSurfaceGrounded = agl <= 0.20;
        IsJetpackFiring = false;

        Vector3d accel = grav;

        if (IsSurfaceGrounded && System.Math.Abs(jetUp) < 0.1)
        {
            // Surface walking & bouncy lunar hops
            Vector3d walkDir = (fwd * moveFwd + right * moveRight);
            if (walkDir.LengthSquared > 0.01)
            {
                walkDir = walkDir.Normalized;
                _walkCycle += dt * 8.0;
                Vector3d targetVel = surfaceVel + walkDir * 3.8;
                VelocityBodyRel = Vector3d.Lerp(VelocityBodyRel, targetVel, System.Math.Clamp(dt * 10.0, 0.0, 1.0));
            }
            else
            {
                VelocityBodyRel = Vector3d.Lerp(VelocityBodyRel, surfaceVel, System.Math.Clamp(dt * 8.0, 0.0, 1.0));
            }

            if (jump)
            {
                VelocityBodyRel += up * 4.2;
                IsSurfaceGrounded = false;
            }
        }
        else
        {
            // Freefall / Orbital MMU Jetpack (6-DOF thrust)
            Vector3d jetCmd = fwd * moveFwd + right * moveRight + up * (jetUp + (jump ? 1.0 : 0.0));
            if (jetCmd.LengthSquared > 0.01 && EvaPropellant > 0.0)
            {
                double jetAccel = 4.6; // Enough to lift off Selene/Mintaka and maneuver smoothly in orbit!
                accel += jetCmd.Normalized * jetAccel;
                EvaPropellant = System.Math.Max(0.0, EvaPropellant - dt * 0.14);
                IsJetpackFiring = true;
            }
        }

        VelocityBodyRel += accel * dt;
        PositionBodyRel += VelocityBodyRel * dt;

        // Clamp cleanly above planetary terrain surface
        double newRadius = PositionBodyRel.Length;
        if (newRadius < terrainRadius + 0.08)
        {
            Vector3d n = PositionBodyRel.Normalized;
            PositionBodyRel = n * (terrainRadius + 0.08);
            double vIn = Vector3d.Dot(VelocityBodyRel - surfaceVel, n);
            if (vIn < 0.0)
                VelocityBodyRel -= n * vIn;
            IsSurfaceGrounded = true;
        }

        Position = (PositionBodyRel - floatingOriginBodyRel).ToGodot();
        Quaternion = Quaterniond.FromToRotation(Vector3d.UnitY, PositionBodyRel.Normalized).ToGodot();
        if (_jetpackGlow is not null)
            _jetpackGlow.Visible = IsJetpackFiring;
    }

    /// <summary>
    /// Creates a crisp 3D Mission Flag mesh to place persistently on a planetary surface.
    /// </summary>
    public static Node3D CreatePlantedFlagVisual(string plaqueTitle)
    {
        var root = new Node3D { Name = $"Flag_{plaqueTitle}" };
        var poleMat = PartMeshFactory.CreateMaterial(new Color(0.82f, 0.85f, 0.88f), 0.7f, 0.3f);
        var bannerMat = PartMeshFactory.CreateMaterial(new Color(0.16f, 0.52f, 0.92f), 0.05f, 0.65f);
        var stripeMat = PartMeshFactory.CreateMaterial(new Color(1.0f, 0.78f, 0.18f), 0.1f, 0.5f);

        root.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.03f, BottomRadius = 0.035f, Height = 2.2f, RadialSegments = 8 },
            MaterialOverride = poleMat,
            Position = new Vector3(0, 1.1f, 0)
        });
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(1.25f, 0.72f, 0.03f) },
            MaterialOverride = bannerMat,
            Position = new Vector3(0.64f, 1.82f, 0)
        });
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(1.26f, 0.14f, 0.04f) },
            MaterialOverride = stripeMat,
            Position = new Vector3(0.64f, 1.82f, 0)
        });
        return root;
    }
}
