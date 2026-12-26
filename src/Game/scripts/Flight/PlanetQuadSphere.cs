using Apogee.Game.Bridge;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Renders the active CelestialBody using a dual-scale Floating-Origin architecture:
/// 1. High-resolution dynamic surface patch generated directly beneath the vessel using
///    CelestialBody.SampleTerrainHeightMeters (exact parity with SimCore terrain collision).
/// 2. Camera-relative Scaled-Space orbital planet sphere + Rayleigh/Mie atmosphere limb shader
///    for zero Z-fighting from launchpad all the way to lunar transfer orbit.
/// 3. Stylized Aurelia Space Center Launchpad & gantry at the equatorial launch site.
/// </summary>
public partial class PlanetQuadSphere : Node3D
{
    private const double ScaledFactor = 1.0 / 1000.0; // 1 km = 1 unit in scaled rendering

    private CelestialBody _body = null!;
    private MeshInstance3D _orbitalSphere = null!;
    private MeshInstance3D _atmosphereShell = null!;
    private ShaderMaterial? _atmosphereMat;
    private ShaderMaterial? _cloudMat;
    private MeshInstance3D _localTerrainPatch = null!;
    private Node3D _launchpadRoot = null!;
    private Node3D _landingCrosshair = null!;

    private Vector3d _lastPatchDir = Vector3d.Zero;
    private double _lastPatchSpacing = -1.0;

    public void Initialize(CelestialBody body)
    {
        _body = body;
        _atmosphereMat = null;
        _cloudMat = null;
        foreach (Node c in GetChildren()) c.QueueFree();

        BuildOrbitalPlanetMesh();
        BuildLocalTerrainPatchNode();
        BuildLaunchpad();
        BuildLandingCrosshair();
        _lastPatchDir = Vector3d.Zero;
        _lastPatchSpacing = -1.0;
    }

    private void BuildLandingCrosshair()
    {
        _landingCrosshair = new Node3D { Name = "TrajectoriesCrosshair", Visible = false };
        var redMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(1.0f, 0.22f, 0.18f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.25f, 0.15f),
            EmissionEnergyMultiplier = 2.2f,
            NoDepthTest = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _landingCrosshair.AddChild(new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 18f, OuterRadius = 24f },
            MaterialOverride = redMat
        });
        _landingCrosshair.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(70f, 2f, 4f) },
            MaterialOverride = redMat
        });
        _landingCrosshair.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(4f, 2f, 70f) },
            MaterialOverride = redMat
        });
        AddChild(_landingCrosshair);
    }

    public void UpdateLandingMarker(bool visible, Vector3d impactBodyFixed, double ut, Vector3d floatingOriginBodyRel)
    {
        if (_landingCrosshair is null || _body is null) return;
        _landingCrosshair.Visible = visible;
        if (!visible) return;

        Vector3d impactInertial = _body.RotateToInertial(impactBodyFixed, ut);
        Vector3d localPos = impactInertial - floatingOriginBodyRel;
        if (localPos.LengthSquared > 55_000.0 * 55_000.0)
        {
            _landingCrosshair.Visible = false;
            return;
        }
        _landingCrosshair.Position = localPos.ToGodot();
        _landingCrosshair.Quaternion = Quaterniond.FromToRotation(Vector3d.UnitY, impactInertial.Normalized).ToGodot();
    }

    private void BuildOrbitalPlanetMesh()
    {
        // Build vertex-colored procedural sphere matching the body's heightmap & biome colors
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);

        const int latSteps = 44;
        const int lonSteps = 88;
        float scaledRadius = (float)(_body.RadiusMeters * ScaledFactor);

        Color lowCol = SimMathBridge.ToColor(_body.OceanOrLowlandColorRgb);
        Color midCol = SimMathBridge.ToColor(_body.SurfaceColorRgb);
        Color highCol = SimMathBridge.ToColor(_body.HighlandColorRgb);

        Vector3 SampleVertex(int latIdx, int lonIdx, out Color col, out Vector3 normal)
        {
            double phi = System.Math.PI * latIdx / latSteps;
            double theta = AstroConstants.TwoPi * lonIdx / lonSteps;
            double sinP = System.Math.Sin(phi);
            Vector3d dir = new(sinP * System.Math.Cos(theta), System.Math.Cos(phi), -sinP * System.Math.Sin(theta));
            double h = _body.SampleTerrainHeightMeters(dir);
            double normH = _body.TerrainHeightScaleMeters > 1.0
                ? System.Math.Clamp(h / _body.TerrainHeightScaleMeters, 0.0, 1.0)
                : 0.0;

            if (_body.HasOcean && h <= 1.0)
                col = lowCol;
            else if (normH < 0.55)
                col = lowCol.Lerp(midCol, (float)(normH / 0.55));
            else
                col = midCol.Lerp(highCol, (float)((normH - 0.55) / 0.45));

            normal = dir.ToGodot();
            float r = (float)((_body.RadiusMeters + h) * ScaledFactor);
            return normal * r;
        }

        for (int lat = 0; lat < latSteps; lat++)
        {
            for (int lon = 0; lon < lonSteps; lon++)
            {
                Vector3 v00 = SampleVertex(lat, lon, out Color c00, out Vector3 n00);
                Vector3 v10 = SampleVertex(lat + 1, lon, out Color c10, out Vector3 n10);
                Vector3 v11 = SampleVertex(lat + 1, lon + 1, out Color c11, out Vector3 n11);
                Vector3 v01 = SampleVertex(lat, lon + 1, out Color c01, out Vector3 n01);

                AddTri(st, v00, n00, c00, v10, n10, c10, v11, n11, c11);
                AddTri(st, v00, n00, c00, v11, n11, c11, v01, n01, c01);
            }
        }

        var planetMat = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = _body.HasOcean ? 0.68f : 0.94f,
            Metallic = 0.04f
        };

        _orbitalSphere = new MeshInstance3D
        {
            Name = "OrbitalPlanetSphere",
            Mesh = st.Commit(),
            MaterialOverride = planetMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_orbitalSphere);

        // EVE-style drifting cloud deck + Atmosphere Rayleigh limb shell for atmospheric bodies
        if (_body.Atmosphere.HasAtmosphere)
        {
            var cloudShader = GD.Load<Shader>("res://shaders/clouds.gdshader");
            if (cloudShader is not null)
            {
                _cloudMat = new ShaderMaterial { Shader = cloudShader };
                float cloudR = (float)((_body.RadiusMeters + 11_000.0) * ScaledFactor);
                _orbitalSphere.AddChild(new MeshInstance3D
                {
                    Name = "EveCloudShell",
                    Mesh = new SphereMesh { Radius = cloudR, Height = cloudR * 2f, RadialSegments = 48, Rings = 24 },
                    MaterialOverride = _cloudMat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                });
            }

            var shader = GD.Load<Shader>("res://shaders/atmosphere.gdshader");
            _atmosphereMat = new ShaderMaterial { Shader = shader };
            _atmosphereMat.SetShaderParameter("scatter_color", SimMathBridge.ToColor(_body.AtmosphereColorRgb));
            _atmosphereMat.SetShaderParameter("intensity", 1.75f);

            float atmoR = (float)((_body.RadiusMeters + _body.Atmosphere.HeightMeters * 0.92) * ScaledFactor);
            _atmosphereShell = new MeshInstance3D
            {
                Name = "AtmosphereShell",
                Mesh = new SphereMesh { Radius = atmoR, Height = atmoR * 2f, RadialSegments = 48, Rings = 24 },
                MaterialOverride = _atmosphereMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _orbitalSphere.AddChild(_atmosphereShell);
        }
    }

    private void BuildLocalTerrainPatchNode()
    {
        var mat = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = 0.88f,
            Metallic = 0.02f
        };
        _localTerrainPatch = new MeshInstance3D
        {
            Name = "LocalTerrainPatch",
            MaterialOverride = mat
        };
        AddChild(_localTerrainPatch);
    }

    private void BuildLaunchpad()
    {
        _launchpadRoot = new Node3D { Name = "Launchpad" };
        AddChild(_launchpadRoot);

        if (!_body.IsHomeworld)
        {
            _launchpadRoot.Visible = false;
            return;
        }

        // Concrete octagonal pad + yellow blast ring + launch service tower
        var concreteMat = Visuals.PartMeshFactory.CreateMaterial(new Color(0.36f, 0.38f, 0.40f), 0.1f, 0.88f);
        var hazardMat = Visuals.PartMeshFactory.CreateMaterial(new Color(0.92f, 0.72f, 0.12f), 0.25f, 0.5f);
        var towerMat = Visuals.PartMeshFactory.CreateMaterial(new Color(0.76f, 0.22f, 0.16f), 0.35f, 0.45f);

        _launchpadRoot.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 26f, BottomRadius = 32f, Height = 2.4f, RadialSegments = 8 },
            MaterialOverride = concreteMat,
            Position = new Vector3(0, -1.2f, 0)
        });
        _launchpadRoot.AddChild(new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 8.5f, OuterRadius = 9.2f },
            MaterialOverride = hazardMat,
            Position = new Vector3(0, 0.06f, 0)
        });
        // Red gantry tower beside pad
        _launchpadRoot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(2.8f, 26f, 2.8f) },
            MaterialOverride = towerMat,
            Position = new Vector3(13.5f, 13f, 0)
        });
        _launchpadRoot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(8.5f, 1.0f, 1.6f) },
            MaterialOverride = towerMat,
            Position = new Vector3(9.2f, 18f, 0)
        });

        // Aurelia Space Center 1,400m Asphalt Runway stretching Eastward (-Z local) beside the pad
        var asphaltMat = Visuals.PartMeshFactory.CreateMaterial(new Color(0.15f, 0.16f, 0.18f), 0.08f, 0.92f);
        var stripeMat = Visuals.PartMeshFactory.CreateMaterial(new Color(0.95f, 0.96f, 0.98f), 0.05f, 0.6f);
        var runway = new Node3D { Name = "AureliaRunway", Position = new Vector3(58f, -0.4f, -660f) };
        _launchpadRoot.AddChild(runway);
        runway.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(42f, 1.0f, 1400f) },
            MaterialOverride = asphaltMat
        });
        for (int s = -640; s <= 640; s += 80)
        {
            runway.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(1.4f, 0.08f, 32f) },
                MaterialOverride = stripeMat,
                Position = new Vector3(0, 0.52f, s)
            });
        }
    }

    /// <summary>
    /// Updates camera-relative orbital sphere transform, high-res surface terrain patch, and launchpad alignment.
    /// </summary>
    public void UpdateForVessel(
        Vector3d vesselRelPos,
        Vector3d floatingOriginBodyRel,
        double ut,
        Vector3d sunDirWorld)
    {
        if (_body is null) return;

        double altitudeAgl = _body.GetAltitudeAboveTerrain(vesselRelPos, ut);

        // 1. Keep scaled orbital sphere positioned smoothly behind the vessel
        Vector3d bodyCenterLocal = -floatingOriginBodyRel;
        _orbitalSphere.Position = (bodyCenterLocal * ScaledFactor).ToGodot();
        _orbitalSphere.Rotation = new Vector3(0, (float)_body.GetRotationAngleRad(ut), 0);

        // Keep orbital sphere visible from high altitude & orbit, seamlessly hand over near-field to local patch
        bool showLocalPatch = altitudeAgl < 45_000.0;
        _orbitalSphere.Visible = altitudeAgl > 8_000.0;
        _localTerrainPatch.Visible = showLocalPatch;

        if (_atmosphereMat is not null)
            _atmosphereMat.SetShaderParameter("sun_direction", sunDirWorld.Normalized.ToGodot());
        if (_cloudMat is not null)
        {
            _cloudMat.SetShaderParameter("sun_direction", sunDirWorld.Normalized.ToGodot());
            _cloudMat.SetShaderParameter("time_offset", (float)(ut * 0.04));
        }

        // 2. Rebuild dynamic quad-patch mesh when vessel moves or changes altitude band
        if (showLocalPatch)
        {
            double targetSpacing = altitudeAgl < 1_500.0 ? 45.0
                                 : altitudeAgl < 8_000.0 ? 180.0
                                 : 650.0;

            Vector3d subDirBodyFixed = _body.RotateToBodyFixed(vesselRelPos.Normalized, ut);
            double angularMove = Vector3d.AngleBetween(subDirBodyFixed, _lastPatchDir);
            double moveMeters = angularMove * _body.RadiusMeters;

            if (_lastPatchSpacing != targetSpacing || moveMeters > targetSpacing * 4.0)
            {
                RebuildLocalPatchMesh(subDirBodyFixed, targetSpacing);
                _lastPatchDir = subDirBodyFixed;
                _lastPatchSpacing = targetSpacing;
            }

            // Transform local patch from body-fixed into floating-origin local space
            Quaterniond bodyRot = Quaterniond.FromAxisAngle(Vector3d.UnitY, _body.GetRotationAngleRad(ut));
            _localTerrainPatch.Position = bodyCenterLocal.ToGodot();
            _localTerrainPatch.Quaternion = bodyRot.ToGodot();
        }

        // 3. Position Aurelia Launchpad cleanly at body-fixed equatorial (R + 12, 0, 0)
        if (_body.IsHomeworld)
        {
            Vector3d padBodyFixed = Vector3d.UnitX * (_body.RadiusMeters + 12.0);
            Vector3d padInertial = _body.RotateToInertial(padBodyFixed, ut);
            Vector3d padLocal = padInertial - floatingOriginBodyRel;
            double distSq = padLocal.LengthSquared;
            _launchpadRoot.Visible = distSq < 60_000.0 * 60_000.0;
            if (_launchpadRoot.Visible)
            {
                _launchpadRoot.Position = padLocal.ToGodot();
                Vector3d up = padInertial.Normalized;
                _launchpadRoot.Quaternion = Quaterniond.FromToRotation(Vector3d.UnitY, up).ToGodot();
            }
        }
    }

    private void RebuildLocalPatchMesh(Vector3d centerDirBodyFixed, double gridSpacingMeters)
    {
        const int halfCells = 18;
        int side = halfCells * 2 + 1;

        var frame = CelestialBody.GetLocalSurfaceFrame(centerDirBodyFixed);
        double angularStep = gridSpacingMeters / _body.RadiusMeters;

        Color lowCol = SimMathBridge.ToColor(_body.OceanOrLowlandColorRgb);
        Color midCol = SimMathBridge.ToColor(_body.SurfaceColorRgb);
        Color highCol = SimMathBridge.ToColor(_body.HighlandColorRgb);

        var verts = new Vector3[side * side];
        var cols = new Color[side * side];
        var norms = new Vector3[side * side];

        for (int gz = 0; gz < side; gz++)
        {
            double dz = (gz - halfCells) * angularStep;
            for (int gx = 0; gx < side; gx++)
            {
                double dx = (gx - halfCells) * angularStep;
                Vector3d dir = (centerDirBodyFixed + frame.East * dx + frame.North * dz).Normalized;
                double h = _body.SampleTerrainHeightMeters(dir);
                double r = _body.RadiusMeters + h;

                // Vertices stored relative to body center in body-fixed frame; wait — keep relative to centerDir * R so floats stay crisp!
                // Actually PlanetQuadSphere positions _localTerrainPatch at bodyCenterLocal (up to 600km!), so offset vertices around patch origin!
                Vector3d posBodyFixed = dir * r;
                int idx = gz * side + gx;
                verts[idx] = posBodyFixed.ToGodot();
                norms[idx] = dir.ToGodot();

                double normH = _body.TerrainHeightScaleMeters > 1.0
                    ? System.Math.Clamp(h / _body.TerrainHeightScaleMeters, 0.0, 1.0)
                    : 0.0;

                if (_body.HasOcean && h <= 1.0)
                    cols[idx] = lowCol;
                else if (normH < 0.55)
                    cols[idx] = lowCol.Lerp(midCol, (float)(normH / 0.55));
                else
                    cols[idx] = midCol.Lerp(highCol, (float)((normH - 0.55) / 0.45));
            }
        }

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        for (int gz = 0; gz < side - 1; gz++)
        {
            for (int gx = 0; gx < side - 1; gx++)
            {
                int i00 = gz * side + gx;
                int i10 = (gz + 1) * side + gx;
                int i11 = (gz + 1) * side + (gx + 1);
                int i01 = gz * side + (gx + 1);

                AddTri(st, verts[i00], norms[i00], cols[i00], verts[i01], norms[i01], cols[i01], verts[i11], norms[i11], cols[i11]);
                AddTri(st, verts[i00], norms[i00], cols[i00], verts[i11], norms[i11], cols[i11], verts[i10], norms[i10], cols[i10]);
            }
        }

        _localTerrainPatch.Mesh = st.Commit();
    }

    private static void AddTri(
        SurfaceTool st,
        Vector3 v0, Vector3 n0, Color c0,
        Vector3 v1, Vector3 n1, Color c1,
        Vector3 v2, Vector3 n2, Color c2)
    {
        st.SetNormal(n0); st.SetColor(c0); st.AddVertex(v0);
        st.SetNormal(n1); st.SetColor(c1); st.AddVertex(v1);
        st.SetNormal(n2); st.SetColor(c2); st.AddVertex(v2);
    }
}
