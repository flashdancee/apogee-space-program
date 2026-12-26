using Apogee.Game.Bridge;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Genuine KSP-style 3D NavBall rendered inside a HUD SubViewport with a procedurally generated
/// blue/brown attitude sphere, horizon/pitch ladder, fixed aircraft reticle, and live orbital markers
/// (Prograde, Retrograde, Normal, Anti-Normal, Radial Out/In, and Maneuver Node).
/// </summary>
public partial class NavBall3D : Control
{
    private const int BallSizePx = 196;

    private SubViewport _viewport = null!;
    private MeshInstance3D _ballSphere = null!;
    private Control _overlayLayer = null!;
    private readonly Dictionary<string, Label> _markers = new();
    private Label _headingLabel = null!;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(BallSizePx, BallSizePx + 24);
        Size = CustomMinimumSize;

        var container = new SubViewportContainer
        {
            Position = Vector2.Zero,
            Size = new Vector2(BallSizePx, BallSizePx),
            Stretch = true
        };
        AddChild(container);

        _viewport = new SubViewport
        {
            Size = new Vector2I(BallSizePx, BallSizePx),
            TransparentBg = true,
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        container.AddChild(_viewport);

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0, 0, 0, 0),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = Colors.White,
            AmbientLightEnergy = 1.0f
        };
        _viewport.AddChild(new WorldEnvironment { Environment = env });

        var cam = new Camera3D
        {
            Position = new Vector3(0, 0, 2.55f),
            Fov = 46f
        };
        _viewport.AddChild(cam);
        cam.LookAt(Vector3.Zero, Vector3.Up);

        var ballMat = new StandardMaterial3D
        {
            AlbedoTexture = GenerateNavBallTexture(),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _ballSphere = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 1.0f, Height = 2.0f, RadialSegments = 48, Rings = 24 },
            MaterialOverride = ballMat
        };
        _viewport.AddChild(_ballSphere);

        // 2D crisp reticle & dynamic vector markers projected over the front hemisphere
        _overlayLayer = new Control
        {
            Position = Vector2.Zero,
            Size = new Vector2(BallSizePx, BallSizePx),
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_overlayLayer);

        // Fixed orange center reticle
        var reticle = new Label
        {
            Text = "─ v ─",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Position = new Vector2(BallSizePx * 0.5f - 24, BallSizePx * 0.5f - 11),
            Size = new Vector2(48, 22)
        };
        reticle.AddThemeFontSizeOverride("font_size", 16);
        reticle.AddThemeColorOverride("font_color", new Color(1.0f, 0.58f, 0.10f));
        _overlayLayer.AddChild(reticle);

        CreateMarker("Prograde", "◎", new Color(0.76f, 1.0f, 0.22f));
        CreateMarker("Retrograde", "⊗", new Color(0.76f, 1.0f, 0.22f));
        CreateMarker("Normal", "△", new Color(0.95f, 0.32f, 0.92f));
        CreateMarker("AntiNormal", "▽", new Color(0.95f, 0.32f, 0.92f));
        CreateMarker("RadialOut", "◇", new Color(0.22f, 0.88f, 1.0f));
        CreateMarker("RadialIn", "◆", new Color(0.22f, 0.88f, 1.0f));
        CreateMarker("Maneuver", "✦", new Color(0.32f, 0.56f, 1.0f));
        CreateMarker("Target", "⊕", new Color(1.0f, 0.28f, 0.68f));
        CreateMarker("AntiTarget", "⊘", new Color(1.0f, 0.28f, 0.68f));
        CreateMarker("TargetPrograde", "▷", new Color(1.0f, 0.78f, 0.22f));
        CreateMarker("TargetRetrograde", "◁", new Color(1.0f, 0.78f, 0.22f));

        _headingLabel = new Label
        {
            Text = "HDG 090°  PIT +90°",
            HorizontalAlignment = HorizontalAlignment.Center,
            Position = new Vector2(0, BallSizePx + 2),
            Size = new Vector2(BallSizePx, 20)
        };
        _headingLabel.AddThemeFontSizeOverride("font_size", 12);
        _headingLabel.AddThemeColorOverride("font_color", new Color(0.86f, 0.92f, 1.0f));
        AddChild(_headingLabel);
    }

    private void CreateMarker(string key, string glyph, Color color)
    {
        var lbl = new Label
        {
            Text = glyph,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Size = new Vector2(22, 22),
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        lbl.AddThemeFontSizeOverride("font_size", 16);
        lbl.AddThemeColorOverride("font_color", color);
        _overlayLayer.AddChild(lbl);
        _markers[key] = lbl;
    }

    /// <summary>
    /// Updates 3D NavBall attitude and projects orbital, maneuver, and rendezvous target direction markers.
    /// </summary>
    public void UpdateNavBall(
        Quaterniond vesselOrientationWorld,
        LocalSurfaceFrame surfaceFrame,
        Vector3d progradeWorld,
        Vector3d normalWorld,
        Vector3d radialOutWorld,
        Vector3d? maneuverDirWorld,
        Vector3d? targetDirWorld = null,
        Vector3d? targetRelProgradeWorld = null)
    {
        // Surface-aligned basis: X = East, Y = Up (sky hemisphere), Z = South (-North)
        // Standard NavBall texture has +Y = Sky (Blue), -Y = Ground (Brown), +Z = South / -Z = North
        Quaterniond surfaceQuat = Quaterniond.FromBasis(surfaceFrame.East, surfaceFrame.Up, -surfaceFrame.North);

        // Rocket nose is +Y in vessel local space; camera looks along -Z into the NavBall.
        // Map vessel nose (+Y) onto camera forward (-Z) by rotating -90 deg around X.
        Quaterniond noseToForward = Quaterniond.FromAxisAngle(Vector3d.UnitX, -AstroConstants.HalfPi);
        Quaterniond navQuat = (vesselOrientationWorld * noseToForward).Conjugate * surfaceQuat;
        _ballSphere.Quaternion = navQuat.Normalized.ToGodot();

        // Compute Pitch & Heading readouts for the nose vector
        Vector3d noseWorld = vesselOrientationWorld.Rotate(Vector3d.UnitY).Normalized;
        double pitchDeg = System.Math.Asin(System.Math.Clamp(Vector3d.Dot(noseWorld, surfaceFrame.Up), -1.0, 1.0)) * AstroConstants.RadToDeg;
        double eastComp = Vector3d.Dot(noseWorld, surfaceFrame.East);
        double northComp = Vector3d.Dot(noseWorld, surfaceFrame.North);
        double headingDeg = (System.Math.Atan2(eastComp, northComp) * AstroConstants.RadToDeg + 360.0) % 360.0;
        _headingLabel.Text = $"HDG {headingDeg:000}°   PIT {pitchDeg:+00;-00;+00}°";

        // Project markers into vessel-view frame (camera looks down nose = +Y of vessel)
        Quaterniond worldToVessel = vesselOrientationWorld.Conjugate;
        ProjectMarker("Prograde", worldToVessel.Rotate(progradeWorld));
        ProjectMarker("Retrograde", worldToVessel.Rotate(-progradeWorld));
        ProjectMarker("Normal", worldToVessel.Rotate(normalWorld));
        ProjectMarker("AntiNormal", worldToVessel.Rotate(-normalWorld));
        ProjectMarker("RadialOut", worldToVessel.Rotate(radialOutWorld));
        ProjectMarker("RadialIn", worldToVessel.Rotate(-radialOutWorld));

        if (maneuverDirWorld is { LengthSquared: > 0.25 } man)
            ProjectMarker("Maneuver", worldToVessel.Rotate(man.Normalized));
        else
            _markers["Maneuver"].Visible = false;

        if (targetDirWorld is { LengthSquared: > 0.25 } tgt)
        {
            ProjectMarker("Target", worldToVessel.Rotate(tgt.Normalized));
            ProjectMarker("AntiTarget", worldToVessel.Rotate(-tgt.Normalized));
        }
        else
        {
            _markers["Target"].Visible = false;
            _markers["AntiTarget"].Visible = false;
        }

        if (targetRelProgradeWorld is { LengthSquared: > 0.25 } relPro)
        {
            ProjectMarker("TargetPrograde", worldToVessel.Rotate(relPro.Normalized));
            ProjectMarker("TargetRetrograde", worldToVessel.Rotate(-relPro.Normalized));
        }
        else
        {
            _markers["TargetPrograde"].Visible = false;
            _markers["TargetRetrograde"].Visible = false;
        }
    }

    private void ProjectMarker(string key, Vector3d dirVesselLocal)
    {
        var lbl = _markers[key];
        if (dirVesselLocal.LengthSquared < 0.01)
        {
            lbl.Visible = false;
            return;
        }

        Vector3d d = dirVesselLocal.Normalized;
        // Front hemisphere: d.Y > 0 means in front of the rocket's nose
        if (d.Y < -0.05)
        {
            lbl.Visible = false;
            return;
        }

        float radiusPx = BallSizePx * 0.41f;
        float cx = BallSizePx * 0.5f;
        float cy = BallSizePx * 0.5f;

        // Vessel local X = right, local Z = belly/down (screen +Y)
        float sx = cx + (float)d.X * radiusPx;
        float sy = cy + (float)d.Z * radiusPx;

        lbl.Visible = true;
        lbl.Position = new Vector2(sx - 11f, sy - 11f);
        lbl.Modulate = d.Y > 0.1f ? Colors.White : new Color(1, 1, 1, 0.45f);
    }

    private static ImageTexture GenerateNavBallTexture()
    {
        const int w = 512;
        const int h = 256;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgb8);

        var skyBlue = new Color(0.16f, 0.45f, 0.78f);
        var skyDark = new Color(0.11f, 0.33f, 0.62f);
        var groundBrown = new Color(0.56f, 0.34f, 0.16f);
        var groundDark = new Color(0.42f, 0.24f, 0.11f);
        var horizonWhite = new Color(0.95f, 0.96f, 0.98f);
        var northOrange = new Color(0.96f, 0.46f, 0.12f);
        var gridLine = new Color(0.82f, 0.88f, 0.94f);

        for (int y = 0; y < h; y++)
        {
            float v = (float)y / (h - 1); // 0 = top (+Y sky), 0.5 = horizon, 1 = bottom (-Y ground)
            float pitchDeg = (0.5f - v) * 180f;

            for (int x = 0; x < w; x++)
            {
                float u = (float)x / w;
                float lonDeg = u * 360f;

                Color c = pitchDeg >= 0f
                    ? skyBlue.Lerp(skyDark, Mathf.Clamp(pitchDeg / 90f, 0f, 1f) * 0.55f)
                    : groundBrown.Lerp(groundDark, Mathf.Clamp(-pitchDeg / 90f, 0f, 1f) * 0.55f);

                // Crisp artificial horizon band
                if (MathF.Abs(pitchDeg) < 2.2f)
                {
                    c = horizonWhite;
                }
                else
                {
                    // Pitch rings every 30 degrees
                    float remPitch = MathF.Abs(pitchDeg % 30f);
                    if (remPitch < 1.2f || remPitch > 28.8f)
                        c = c.Lerp(gridLine, 0.55f);

                    // Heading meridian lines every 45 degrees
                    float remLon = lonDeg % 45f;
                    if ((remLon < 1.3f || remLon > 43.7f) && MathF.Abs(pitchDeg) < 78f)
                    {
                        bool isNorthMeridian = lonDeg < 2.0f || lonDeg > 358.0f;
                        c = isNorthMeridian ? northOrange : c.Lerp(gridLine, 0.48f);
                    }
                }

                img.SetPixel(x, y, c);
            }
        }

        return ImageTexture.CreateFromImage(img);
    }
}
