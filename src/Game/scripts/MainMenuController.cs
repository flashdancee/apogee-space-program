using Apogee.Game.Autoload;
using Apogee.Game.Bridge;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game;

/// <summary>
/// Space-themed main menu featuring a live rotating 3D Aurelia + Selene backdrop,
/// career science summary, quick-launch presets, and direct entry to the VAB.
/// </summary>
public partial class MainMenuController : Node3D
{
    private MeshInstance3D _planetMesh = null!;
    private Node3D _moonOrbitPivot = null!;
    private Camera3D _camera = null!;

    public override void _Ready()
    {
        Build3DBackdrop();
        BuildMenuUi();
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _planetMesh?.RotateY(dt * 0.08f);
        _moonOrbitPivot?.RotateY(dt * 0.14f);
    }

    private void Build3DBackdrop()
    {
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.01f, 0.014f, 0.028f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.14f, 0.18f, 0.28f),
            AmbientLightEnergy = 0.45f,
            GlowEnabled = true,
            GlowIntensity = 0.45f
        };
        AddChild(new WorldEnvironment { Environment = env });

        var sun = new DirectionalLight3D
        {
            LightEnergy = 2.2f,
            LightColor = new Color(1.0f, 0.96f, 0.88f),
            RotationDegrees = new Vector3(-22f, 40f, 0f)
        };
        AddChild(sun);

        _camera = new Camera3D
        {
            Position = new Vector3(-2.6f, 1.4f, 9.5f),
            Fov = 48.0f
        };
        AddChild(_camera);
        _camera.LookAt(new Vector3(1.8f, 0.0f, 0.0f), Vector3.Up);

        // Starfield points
        var rng = new Random(1337);
        var starIm = new ImmediateMesh();
        var starMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            PointSize = 2.0f
        };
        starIm.SurfaceBegin(Mesh.PrimitiveType.Points, starMat);
        for (int i = 0; i < 900; i++)
        {
            float theta = (float)(rng.NextDouble() * System.Math.PI * 2.0);
            float phi = (float)System.Math.Acos(2.0 * rng.NextDouble() - 1.0);
            float r = 90.0f;
            var pos = new Vector3(
                r * MathF.Sin(phi) * MathF.Cos(theta),
                r * MathF.Cos(phi),
                r * MathF.Sin(phi) * MathF.Sin(theta));
            float b = 0.55f + (float)rng.NextDouble() * 0.45f;
            starIm.SurfaceSetColor(new Color(b, b * 0.98f, b));
            starIm.SurfaceAddVertex(pos);
        }
        starIm.SurfaceEnd();
        AddChild(new MeshInstance3D { Mesh = starIm });

        // Homeworld Aurelia preview sphere
        var planetPivot = new Node3D { Position = new Vector3(2.8f, -0.4f, 0.0f) };
        AddChild(planetPivot);

        var planetMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.14f, 0.42f, 0.68f),
            Roughness = 0.72f,
            Metallic = 0.05f
        };
        _planetMesh = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 3.2f, Height = 6.4f, RadialSegments = 48, Rings = 24 },
            MaterialOverride = planetMat
        };
        planetPivot.AddChild(_planetMesh);

        // Atmosphere limb shell
        var atmoShader = GD.Load<Shader>("res://shaders/atmosphere.gdshader");
        var atmoMat = new ShaderMaterial { Shader = atmoShader };
        atmoMat.SetShaderParameter("scatter_color", new Color(0.32f, 0.62f, 1.0f));
        atmoMat.SetShaderParameter("sun_direction", new Vector3(0.65f, 0.35f, 0.68f).Normalized());
        planetPivot.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 3.46f, Height = 6.92f, RadialSegments = 48, Rings = 24 },
            MaterialOverride = atmoMat
        });

        // Orbiting Selene moon
        _moonOrbitPivot = new Node3D { Position = planetPivot.Position };
        AddChild(_moonOrbitPivot);
        var moonMat = new StandardMaterial3D { AlbedoColor = new Color(0.58f, 0.59f, 0.62f), Roughness = 0.92f };
        _moonOrbitPivot.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.52f, Height = 1.04f, RadialSegments = 24, Rings = 12 },
            MaterialOverride = moonMat,
            Position = new Vector3(5.4f, 0.6f, -1.2f)
        });
    }

    private void BuildMenuUi()
    {
        var canvas = new CanvasLayer();
        AddChild(canvas);

        var panel = new PanelContainer
        {
            Position = new Vector2(64, 72),
            CustomMinimumSize = new Vector2(460, 0)
        };
        var panelStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.07f, 0.12f, 0.88f),
            BorderColor = new Color(0.24f, 0.52f, 0.86f, 0.7f),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomLeft = 10,
            CornerRadiusBottomRight = 10,
            ContentMarginLeft = 28,
            ContentMarginRight = 28,
            ContentMarginTop = 24,
            ContentMarginBottom = 24
        };
        panel.AddThemeStyleboxOverride("panel", panelStyle);
        canvas.AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        panel.AddChild(vbox);

        var title = new Label { Text = "APOGEE SPACE PROGRAM" };
        title.AddThemeFontSizeOverride("font_size", 30);
        title.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1.0f));
        vbox.AddChild(title);

        var subtitle = new Label
        {
            Text = "64-Bit Orbital Spaceflight Simulator  •  Godot 4.8 + Jolt Physics",
            AutowrapMode = TextServer.AutowrapMode.Word
        };
        subtitle.AddThemeFontSizeOverride("font_size", 14);
        subtitle.AddThemeColorOverride("font_color", new Color(0.62f, 0.76f, 0.94f));
        vbox.AddChild(subtitle);

        vbox.AddChild(new HSeparator());

        var session = GameSession.Instance;
        double repPct = SimCore.Career.CareerSaveData.ReputationPercent(session.Reputation);
        var statsLabel = new Label
        {
            Text = $"System: {session.SolarSystem.Name} ({session.SolarSystem.Bodies.Count} bodies)  |  Parts: {session.PartRegistry.All.Count}\n" +
                   $"Active Save [{session.Mode}]: Funds ${session.Funds:N0}  |  Science {session.SpendableScience:F1} ⚛  |  Rep {repPct:F0}% ★"
        };
        statsLabel.AddThemeFontSizeOverride("font_size", 13);
        statsLabel.AddThemeColorOverride("font_color", new Color(0.75f, 0.88f, 0.78f));
        vbox.AddChild(statsLabel);

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });

        if (session.HasSavedCareer)
        {
            AddActionButton(vbox, $"Continue Space Program ({session.Mode} Mode)  ▶", new Color(0.14f, 0.52f, 0.34f), () =>
                session.GoToSpaceCenter());
        }

        AddActionButton(vbox, "Start New CAREER Mode (Contracts, Funds, R&D & Facilities)", new Color(0.16f, 0.44f, 0.82f), () =>
        {
            session.StartNewGame(SimCore.Career.GameMode.Career);
            session.GoToSpaceCenter();
        });

        var modeRow = new HBoxContainer();
        modeRow.AddThemeConstantOverride("separation", 8);
        vbox.AddChild(modeRow);
        AddCompactButton(modeRow, "New SCIENCE Mode", new Color(0.36f, 0.26f, 0.58f), () =>
        {
            session.StartNewGame(SimCore.Career.GameMode.Science);
            session.GoToSpaceCenter();
        });
        AddCompactButton(modeRow, "New SANDBOX Mode", new Color(0.52f, 0.34f, 0.14f), () =>
        {
            session.StartNewGame(SimCore.Career.GameMode.Sandbox);
            session.GoToSpaceCenter();
        });

        vbox.AddChild(new HSeparator());

        var loopHint = new Label
        {
            Text = "Career Loop: 1. Accept Contract in Mission Control → 2. Build Rocket in VAB → 3. Launch & Gather Science → 4. Recover Craft → 5. Research New Parts in R&D!",
            AutowrapMode = TextServer.AutowrapMode.Word
        };
        loopHint.AddThemeFontSizeOverride("font_size", 12);
        loopHint.AddThemeColorOverride("font_color", new Color(0.84f, 0.90f, 0.98f));
        vbox.AddChild(loopHint);

        AddActionButton(vbox, "Quit", new Color(0.32f, 0.16f, 0.18f), () => GetTree().Quit());
    }

    private static void AddCompactButton(HBoxContainer parent, string text, Color bg, Action onPressed)
    {
        var btn = new Button { Text = text, CustomMinimumSize = new Vector2(0, 40), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var normal = new StyleBoxFlat
        {
            BgColor = bg,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6
        };
        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeFontSizeOverride("font_size", 14);
        btn.Pressed += onPressed;
        parent.AddChild(btn);
    }

    private static void AddActionButton(VBoxContainer parent, string text, Color bg, Action onPressed)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 42)
        };
        var normal = new StyleBoxFlat
        {
            BgColor = bg,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 14,
            ContentMarginRight = 14
        };
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = bg.Lightened(0.16f);
        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", normal);
        btn.AddThemeFontSizeOverride("font_size", 15);
        btn.Pressed += onPressed;
        parent.AddChild(btn);
    }
}
