using Apogee.Game.Bridge;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Visuals;

/// <summary>
/// Generates stylized, distinct multi-piece procedural 3D meshes, exhaust plumes, parachute canopies,
/// and matching Jolt collision shapes for any PartDefinition loaded from JSON.
/// </summary>
public static class PartMeshFactory
{
    private static Shader? _plumeShader;

    public sealed class PartVisualHandles
    {
        public required Node3D Root { get; init; }
        public MeshInstance3D? PlumeMesh { get; set; }
        public ShaderMaterial? PlumeMaterial { get; set; }
        public Node3D? EngineBellPivot { get; set; }
        public Node3D? ParachuteCanopy { get; set; }
        public Node3D? LandingLegArm { get; set; }
        public Node3D? RcsPuffRoot { get; set; }
        public List<StandardMaterial3D> BodyMaterials { get; } = [];
    }

    public static PartVisualHandles BuildPartVisual(PartInstance part, bool includeFlightFx = true)
    {
        var def = part.Definition;
        var root = new Node3D
        {
            Name = $"Part_{part.InstanceId}",
            Position = part.LocalPosition.ToGodot(),
            Quaternion = part.LocalRotation.ToGodot(),
            Scale = Vector3.One * (float)part.ScaleFactor
        };

        var handles = new PartVisualHandles { Root = root };

        var mainMat = CreateMaterial(SimMathBridge.ToColor(def.ColorRgb), metallic: 0.28f, roughness: 0.42f);
        var accentMat = CreateMaterial(SimMathBridge.ToColor(def.AccentColorRgb), metallic: 0.45f, roughness: 0.35f);
        handles.BodyMaterials.Add(mainMat);
        handles.BodyMaterials.Add(accentMat);

        float rBot = (float)def.RadiusMeters;
        float rTop = (float)def.TopRadiusMeters;
        float h = (float)def.HeightMeters;

        switch (def.Shape)
        {
            case "ConeFrustum":
                AddCylinder(root, rTop, rBot, h, 24, mainMat, Vector3.Zero);
                // Heat collar & cockpit viewport window
                AddCylinder(root, rBot * 1.01f, rBot * 1.01f, h * 0.14f, 24, accentMat, new Vector3(0, -h * 0.42f, 0));
                var windowMat = CreateMaterial(new Color(0.10f, 0.24f, 0.42f), metallic: 0.85f, roughness: 0.12f);
                windowMat.EmissionEnabled = true;
                windowMat.Emission = new Color(0.12f, 0.35f, 0.55f);
                windowMat.EmissionEnergyMultiplier = 0.5f;
                AddBox(root, new Vector3(rBot * 0.42f, h * 0.22f, 0.08f), windowMat, new Vector3(0, h * 0.06f, (rTop + rBot) * 0.48f));
                break;

            case "Octagon":
                AddCylinder(root, rTop, rBot, h, 8, mainMat, Vector3.Zero);
                AddCylinder(root, rTop * 0.72f, rTop * 0.72f, h * 1.06f, 8, accentMat, Vector3.Zero);
                break;

            case "EngineBell":
                // Upper thrust plate / turbopump housing
                AddCylinder(root, rTop, rTop * 0.88f, h * 0.36f, 20, accentMat, new Vector3(0, h * 0.32f, 0));
                // Gimbaled bell nozzle
                var bellPivot = new Node3D { Name = "EngineBellPivot", Position = new Vector3(0, h * 0.12f, 0) };
                root.AddChild(bellPivot);
                handles.EngineBellPivot = bellPivot;
                AddCylinder(bellPivot, rBot * 0.32f, rBot * 0.88f, h * 0.64f, 20, mainMat, new Vector3(0, -h * 0.32f, 0));
                if (includeFlightFx && def.Engine is not null)
                    AttachPlume(bellPivot, handles, rBot * 0.78f, System.Math.Max(2.2f, (float)def.Engine.MaxThrustVacuumKN * 0.015f), new Vector3(0, -h * 0.65f, 0));
                break;

            case "IonEngine":
                AddCylinder(root, rTop, rBot, h * 0.65f, 20, mainMat, new Vector3(0, h * 0.16f, 0));
                var ionGlow = CreateMaterial(new Color(0.28f, 0.78f, 1.0f), metallic: 0.2f, roughness: 0.15f);
                ionGlow.EmissionEnabled = true;
                ionGlow.Emission = new Color(0.25f, 0.76f, 1.0f);
                ionGlow.EmissionEnergyMultiplier = 2.0f;
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new TorusMesh { InnerRadius = rBot * 0.48f, OuterRadius = rBot * 0.82f },
                    MaterialOverride = ionGlow,
                    Position = new Vector3(0, -h * 0.25f, 0)
                });
                if (includeFlightFx && def.Engine is not null)
                    AttachPlume(root, handles, rBot * 0.58f, 2.6f, new Vector3(0, -h * 0.45f, 0));
                break;

            case "NuclearEngine":
                AddCylinder(root, rTop, rTop * 0.92f, h * 0.42f, 20, mainMat, new Vector3(0, h * 0.28f, 0));
                AddCylinder(root, rTop * 0.96f, rTop * 0.96f, h * 0.10f, 20, accentMat, new Vector3(0, h * 0.18f, 0));
                var nukePivot = new Node3D { Name = "EngineBellPivot", Position = new Vector3(0, h * 0.04f, 0) };
                root.AddChild(nukePivot);
                handles.EngineBellPivot = nukePivot;
                AddCylinder(nukePivot, rBot * 0.28f, rBot * 0.76f, h * 0.54f, 20, mainMat, new Vector3(0, -h * 0.28f, 0));
                if (includeFlightFx && def.Engine is not null)
                    AttachPlume(nukePivot, handles, rBot * 0.68f, 4.4f, new Vector3(0, -h * 0.58f, 0));
                break;

            case "RadarDish":
                AddBox(root, new Vector3(0.22f, h * 0.35f, 0.22f), mainMat, Vector3.Zero);
                AddCylinder(root, rBot * 0.15f, rBot * 1.15f, h * 0.25f, 18, accentMat, new Vector3(rBot * 0.7f, 0, 0));
                AddCylinder(root, 0.025f, 0.035f, rBot * 0.85f, 10, mainMat, new Vector3(rBot * 0.85f, h * 0.25f, 0));
                break;

            case "SolarWing":
                AddBox(root, new Vector3(0.18f, h * 0.50f, 0.24f), accentMat, Vector3.Zero);
                AddBox(root, new Vector3(3.4f, h * 0.92f, 0.04f), mainMat, new Vector3(1.85f, 0, 0));
                AddBox(root, new Vector3(3.42f, 0.06f, 0.06f), accentMat, new Vector3(1.85f, 0, 0));
                break;

            case "ScienceLab":
                AddCylinder(root, rTop, rBot, h, 24, mainMat, Vector3.Zero);
                AddCylinder(root, rBot * 1.015f, rBot * 1.015f, h * 0.12f, 24, accentMat, new Vector3(0, h * 0.32f, 0));
                AddCylinder(root, rBot * 1.015f, rBot * 1.015f, h * 0.12f, 24, accentMat, new Vector3(0, -h * 0.32f, 0));
                var labGlow = CreateMaterial(new Color(0.45f, 0.85f, 1.0f), metallic: 0.2f, roughness: 0.2f);
                labGlow.EmissionEnabled = true;
                labGlow.Emission = new Color(0.35f, 0.78f, 1.0f);
                labGlow.EmissionEnergyMultiplier = 0.85f;
                AddBox(root, new Vector3(rBot * 0.55f, h * 0.14f, rBot * 2.04f), labGlow, Vector3.Zero);
                break;

            case "CentrifugeRing":
                AddCylinder(root, rTop * 0.68f, rBot * 0.68f, h, 20, mainMat, Vector3.Zero);
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new TorusMesh { InnerRadius = rBot * 1.55f, OuterRadius = rBot * 2.25f },
                    MaterialOverride = mainMat,
                    Position = Vector3.Zero
                });
                AddBox(root, new Vector3(rBot * 3.8f, 0.24f, 0.24f), accentMat, Vector3.Zero);
                AddBox(root, new Vector3(0.24f, 0.24f, rBot * 3.8f), accentMat, Vector3.Zero);
                break;

            case "SolidBooster":
                AddCylinder(root, rTop, rBot, h * 0.86f, 20, mainMat, new Vector3(0, h * 0.06f, 0));
                AddCylinder(root, rBot * 1.015f, rBot * 1.015f, h * 0.09f, 20, accentMat, new Vector3(0, h * 0.32f, 0));
                AddCylinder(root, rBot * 1.015f, rBot * 1.015f, h * 0.09f, 20, accentMat, new Vector3(0, -h * 0.24f, 0));
                AddCylinder(root, rBot * 0.38f, rBot * 0.68f, h * 0.16f, 18, accentMat, new Vector3(0, -h * 0.42f, 0));
                if (includeFlightFx && def.Engine is not null)
                    AttachPlume(root, handles, rBot * 0.62f, 4.2f, new Vector3(0, -h * 0.52f, 0));
                break;

            case "Ring":
                AddCylinder(root, rTop, rBot, h, 24, mainMat, Vector3.Zero);
                AddCylinder(root, rTop * 1.02f, rBot * 1.02f, h * 0.28f, 24, accentMat, Vector3.Zero);
                break;

            case "DockingRing":
                AddCylinder(root, rTop, rBot, h * 0.75f, 24, mainMat, new Vector3(0, -h * 0.12f, 0));
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new TorusMesh { InnerRadius = rTop * 0.72f, OuterRadius = rTop * 0.96f },
                    MaterialOverride = accentMat,
                    Position = new Vector3(0, h * 0.36f, 0)
                });
                AddCylinder(root, rTop * 0.52f, rTop * 0.56f, h * 0.22f, 16, accentMat, new Vector3(0, h * 0.26f, 0));
                break;

            case "RcsBlock":
                AddBox(root, new Vector3(0.22f, 0.20f, 0.22f), mainMat, Vector3.Zero);
                AddCylinder(root, 0.04f, 0.06f, 0.12f, 10, accentMat, new Vector3(0.12f, 0.12f, 0));
                AddCylinder(root, 0.06f, 0.04f, 0.12f, 10, accentMat, new Vector3(0.12f, -0.12f, 0));
                if (includeFlightFx)
                {
                    var puffRoot = new Node3D { Name = "RcsPuffs", Visible = false };
                    var puffMat = new StandardMaterial3D
                    {
                        AlbedoColor = new Color(0.75f, 0.94f, 1.0f, 0.75f),
                        EmissionEnabled = true,
                        Emission = new Color(0.65f, 0.92f, 1.0f),
                        EmissionEnergyMultiplier = 1.6f,
                        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                    };
                    AddCylinder(puffRoot, 0.04f, 0.16f, 0.85f, 8, puffMat, new Vector3(0.45f, 0, 0));
                    root.AddChild(puffRoot);
                    handles.RcsPuffRoot = puffRoot;
                }
                break;

            case "SphereTank":
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new SphereMesh { Radius = rBot, Height = rBot * 2f, RadialSegments = 18, Rings = 10 },
                    MaterialOverride = mainMat
                });
                AddCylinder(root, rBot * 1.03f, rBot * 1.03f, 0.08f, 18, accentMat, Vector3.Zero);
                break;

            case "Wing":
                // Swept lifting delta wing extending radially outward along +X, thin along Z
                var wingMesh = new PrismMesh { Size = new Vector3(rBot * 1.6f, h, 0.10f) };
                root.AddChild(new MeshInstance3D { Mesh = wingMesh, MaterialOverride = mainMat, Position = new Vector3(rBot * 0.62f, 0, 0) });
                AddBox(root, new Vector3(rBot * 0.28f, h * 0.92f, 0.12f), accentMat, new Vector3(0.08f, 0, 0));
                break;

            case "Elevon":
                AddBox(root, new Vector3(rBot * 1.25f, h, 0.08f), mainMat, new Vector3(rBot * 0.45f, 0, 0));
                AddBox(root, new Vector3(rBot * 1.26f, h * 0.25f, 0.09f), accentMat, new Vector3(rBot * 0.45f, -h * 0.35f, 0));
                break;

            case "Intake":
                AddCylinder(root, rTop * 0.85f, rBot, h, 14, mainMat, Vector3.Zero);
                AddCylinder(root, rTop * 0.72f, rTop * 0.72f, 0.12f, 14, accentMat, new Vector3(0, h * 0.48f, 0));
                break;

            case "WheelGear":
                AddBox(root, new Vector3(0.24f, 0.32f, 0.24f), mainMat, new Vector3(0, 0.2f, 0));
                var gearArm = new Node3D { Name = "LandingLegArm", Position = new Vector3(0, 0.05f, 0) };
                root.AddChild(gearArm);
                handles.LandingLegArm = gearArm;
                AddCylinder(gearArm, 0.05f, 0.05f, h * 0.75f, 10, mainMat, new Vector3(0, -h * 0.35f, 0));
                gearArm.AddChild(new MeshInstance3D
                {
                    Mesh = new CylinderMesh { TopRadius = 0.22f, BottomRadius = 0.22f, Height = 0.16f, RadialSegments = 16 },
                    MaterialOverride = accentMat,
                    Position = new Vector3(0, -h * 0.78f, 0),
                    RotationDegrees = new Vector3(0, 0, 90)
                });
                break;

            case "GooCanister":
                AddCylinder(root, rTop, rBot, h, 16, mainMat, Vector3.Zero);
                var gooMat = CreateMaterial(SimMathBridge.ToColor(def.AccentColorRgb), metallic: 0.1f, roughness: 0.2f);
                gooMat.EmissionEnabled = true;
                gooMat.Emission = SimMathBridge.ToColor(def.AccentColorRgb);
                gooMat.EmissionEnergyMultiplier = 0.65f;
                AddBox(root, new Vector3(rBot * 0.9f, h * 0.45f, 0.08f), gooMat, new Vector3(rBot * 0.75f, 0, 0));
                break;

            case "Antenna":
                AddCylinder(root, rBot, rBot * 1.2f, h * 0.22f, 12, accentMat, new Vector3(0, -h * 0.38f, 0));
                AddCylinder(root, 0.015f, 0.03f, h * 0.85f, 8, mainMat, new Vector3(0, h * 0.08f, 0));
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new SphereMesh { Radius = 0.055f, Height = 0.11f },
                    MaterialOverride = accentMat,
                    Position = new Vector3(0, h * 0.50f, 0)
                });
                break;

            case "Cone":
                AddCylinder(root, rTop, rBot, h, 20, mainMat, Vector3.Zero);
                AddCylinder(root, rBot * 0.65f, rBot * 0.76f, h * 0.16f, 20, accentMat, new Vector3(0, -h * 0.18f, 0));
                break;

            case "Fin":
                // Swept triangular delta stabilizer fin extending radially outward along +X
                var finMesh = new PrismMesh { Size = new Vector3(rBot * 1.5f, h, 0.06f) };
                var finMi = new MeshInstance3D { Mesh = finMesh, MaterialOverride = mainMat, Position = new Vector3(rBot * 0.35f, 0, 0) };
                root.AddChild(finMi);
                AddBox(root, new Vector3(rBot * 0.35f, h * 0.85f, 0.08f), accentMat, new Vector3(0.05f, 0, 0));
                break;

            case "Shield":
                AddCylinder(root, rTop, rBot, h * 0.65f, 24, mainMat, new Vector3(0, h * 0.12f, 0));
                AddCylinder(root, rBot, rBot * 0.72f, h * 0.38f, 24, accentMat, new Vector3(0, -h * 0.32f, 0));
                break;

            case "Dome":
                AddCylinder(root, rTop, rBot, h, 18, mainMat, Vector3.Zero);
                AddCylinder(root, rBot * 1.02f, rBot * 1.02f, h * 0.24f, 18, accentMat, new Vector3(0, -h * 0.36f, 0));
                if (includeFlightFx && def.Parachute is not null)
                    AttachParachuteCanopy(root, handles, h);
                break;

            case "Strut":
                AddBox(root, new Vector3(0.16f, h * 0.42f, 0.16f), accentMat, new Vector3(0, h * 0.15f, 0));
                var legArm = new Node3D { Name = "LandingLegArm", Position = new Vector3(0.04f, 0.0f, 0.0f) };
                root.AddChild(legArm);
                handles.LandingLegArm = legArm;
                AddCylinder(legArm, 0.055f, 0.045f, h, 10, mainMat, new Vector3(0, -h * 0.45f, 0));
                AddCylinder(legArm, 0.14f, 0.16f, 0.06f, 12, accentMat, new Vector3(0, -h * 0.96f, 0));
                break;

            case "Panel":
                AddBox(root, new Vector3(0.10f, h * 0.45f, 0.22f), accentMat, Vector3.Zero);
                AddBox(root, new Vector3(1.15f, h * 0.82f, 0.03f), mainMat, new Vector3(0.62f, 0, 0));
                break;

            case "Box":
                AddBox(root, new Vector3(rBot * 1.4f, h, rBot * 1.4f), mainMat, Vector3.Zero);
                AddBox(root, new Vector3(rBot * 1.5f, h * 0.25f, rBot * 1.5f), accentMat, Vector3.Zero);
                break;

            default: // Cylinder (Fuel tanks, science bay)
                AddCylinder(root, rTop, rBot, h, 24, mainMat, Vector3.Zero);
                // Crisp horizontal stripe bands so roll and staging seams read clearly
                AddCylinder(root, rBot * 1.008f, rBot * 1.008f, System.Math.Min(0.18f, h * 0.14f), 24, accentMat, new Vector3(0, h * 0.36f, 0));
                AddCylinder(root, rBot * 1.008f, rBot * 1.008f, System.Math.Min(0.18f, h * 0.14f), 24, accentMat, new Vector3(0, -h * 0.36f, 0));
                break;
        }

        return handles;
    }

    /// <summary>
    /// Creates a fast, rock-solid Jolt primitive CollisionShape3D matching this part inside a compound RigidBody3D.
    /// </summary>
    public static CollisionShape3D BuildCollisionShape(PartInstance part)
    {
        var def = part.Definition;
        float s = (float)part.ScaleFactor;
        Shape3D shape = def.Shape switch
        {
            "Box" or "Fin" or "Panel" or "Wing" or "Elevon" or "RcsBlock" or "SolarWing" or "RadarDish" => new BoxShape3D
            {
                Size = new Vector3(
                    System.Math.Max(0.12f, (float)def.RadiusMeters * 1.2f * s),
                    System.Math.Max(0.12f, (float)def.HeightMeters * s),
                    System.Math.Max(0.12f, (float)def.RadiusMeters * 0.4f * s))
            },
            "SphereTank" => new SphereShape3D { Radius = System.Math.Max(0.12f, (float)def.RadiusMeters * s) },
            _ => new CylinderShape3D
            {
                Radius = System.Math.Max(0.10f, (float)def.RadiusMeters * s),
                Height = System.Math.Max(0.12f, (float)def.HeightMeters * s)
            }
        };

        return new CollisionShape3D
        {
            Name = $"Col_{part.InstanceId}",
            Shape = shape,
            Position = part.LocalPosition.ToGodot(),
            Quaternion = part.LocalRotation.ToGodot()
        };
    }

    private static void AttachPlume(Node3D parent, PartVisualHandles handles, float radius, float length, Vector3 nozzleOffset)
    {
        _plumeShader ??= GD.Load<Shader>("res://shaders/plume.gdshader");
        var mat = new ShaderMaterial { Shader = _plumeShader };
        mat.SetShaderParameter("throttle", 0.0f);
        mat.SetShaderParameter("vacuum_factor", 0.0f);

        var cone = new CylinderMesh
        {
            TopRadius = radius * 0.85f,
            BottomRadius = radius * 0.08f,
            Height = length,
            RadialSegments = 16,
            Rings = 8,
            CapTop = false,
            CapBottom = false
        };

        var mi = new MeshInstance3D
        {
            Name = "ExhaustPlume",
            Mesh = cone,
            MaterialOverride = mat,
            Position = nozzleOffset + new Vector3(0, -length * 0.5f, 0),
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };

        parent.AddChild(mi);
        handles.PlumeMesh = mi;
        handles.PlumeMaterial = mat;
    }

    private static void AttachParachuteCanopy(Node3D parent, PartVisualHandles handles, float partHeight)
    {
        var canopyRoot = new Node3D
        {
            Name = "ParachuteCanopy",
            Position = new Vector3(0, partHeight * 0.5f, 0),
            Visible = false,
            Scale = new Vector3(0.05f, 0.05f, 0.05f)
        };

        // Risers / shroud lines cone
        var riserMat = CreateMaterial(new Color(0.85f, 0.85f, 0.82f), 0.1f, 0.8f);
        AddCylinder(canopyRoot, 2.2f, 0.15f, 5.2f, 10, riserMat, new Vector3(0, 2.6f, 0));

        // Orange-and-white striped main canopy dome
        var domeMat = CreateMaterial(new Color(0.95f, 0.36f, 0.12f), 0.05f, 0.7f);
        var dome = new SphereMesh { Radius = 3.2f, Height = 2.6f, RadialSegments = 18, Rings = 8, IsHemisphere = true };
        var domeMi = new MeshInstance3D { Mesh = dome, MaterialOverride = domeMat, Position = new Vector3(0, 5.0f, 0) };
        canopyRoot.AddChild(domeMi);

        parent.AddChild(canopyRoot);
        handles.ParachuteCanopy = canopyRoot;
    }

    private static void AddCylinder(Node3D parent, float topR, float botR, float height, int segs, Material mat, Vector3 pos)
    {
        var mesh = new CylinderMesh
        {
            TopRadius = topR,
            BottomRadius = botR,
            Height = height,
            RadialSegments = segs
        };
        parent.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos });
    }

    private static void AddBox(Node3D parent, Vector3 size, Material mat, Vector3 pos)
    {
        var mesh = new BoxMesh { Size = size };
        parent.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos });
    }

    public static StandardMaterial3D CreateMaterial(Color albedo, float metallic, float roughness) => new()
    {
        AlbedoColor = albedo,
        Metallic = metallic,
        Roughness = roughness
    };
}
