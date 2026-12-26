using Apogee.Game.Bridge;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Interactive 3D Solar System Map View rendering celestial bodies, analytical moon orbits,
/// multi-patch PatchedConics vessel trajectories, Ap/Pe/Encounter markers, and a 6-axis Maneuver Node planner.
/// </summary>
public partial class MapViewController : Node3D
{
    private const double MapScale = 1.0 / 100_000.0; // 100 km = 1 Godot unit

    public Camera3D MapCamera { get; private set; } = null!;
    public string TargetBodyId { get; private set; } = "selene";
    public string FocusBodyId { get; private set; } = "aurelia";

    public event Action<ManeuverNode?>? OnManeuverChanged;

    private SolarSystem _system = null!;
    private readonly Dictionary<string, MeshInstance3D> _bodyMeshes = new();
    private readonly Dictionary<string, MeshInstance3D> _bodyOrbitLines = new();
    private MeshInstance3D _vesselIcon = null!;
    private MeshInstance3D _apMarker = null!;
    private MeshInstance3D _peMarker = null!;
    private MeshInstance3D _maneuverMarker = null!;
    private MeshInstance3D _impactMarker = null!;
    private Node3D _patchLinesRoot = null!;

    // Camera orbit parameters
    private float _camYaw = 0.65f;
    private float _camPitch = 0.48f;
    private float _camDist = 180.0f;
    private bool _dragging;
    private Vector2 _lastMouse;

    // Map UI panel for 6-axis maneuver planning, Transfer Window Planner & Kerbal Alarm Clock
    private CanvasLayer _mapUi = null!;
    private Label _encounterLabel = null!;
    private Label _transferWindowLabel = null!;
    private SpinBox _proSpin = null!;
    private SpinBox _nrmSpin = null!;
    private SpinBox _radSpin = null!;
    private Label _nodeTimeLabel = null!;
    private bool _suppressSpinEvents;

    private ManeuverNode? _currentNode;
    private TransferWindowInfo? _lastTransferWindow;
    private double _lastUt;
    private KeplerElements _lastOrbit;
    private string _lastVesselBodyId = "aurelia";

    public void Initialize(SolarSystem system)
    {
        _system = system;
        Visible = false;

        MapCamera = new Camera3D { Fov = 48.0f, Near = 0.2f, Far = 8000.0f };
        AddChild(MapCamera);

        _patchLinesRoot = new Node3D { Name = "PatchedConicLines" };
        AddChild(_patchLinesRoot);

        // Build body spheres & static moon orbital paths around Homeworld
        foreach (var body in _system.Bodies)
        {
            if (body.IsStar) continue;

            float r = System.Math.Max(1.0f, (float)(body.RadiusMeters * MapScale));
            var mat = new StandardMaterial3D
            {
                AlbedoColor = SimMathBridge.ToColor(body.SurfaceColorRgb),
                Roughness = 0.75f
            };
            var sphere = new MeshInstance3D
            {
                Name = $"MapBody_{body.Id}",
                Mesh = new SphereMesh { Radius = r, Height = r * 2f, RadialSegments = 32, Rings = 16 },
                MaterialOverride = mat
            };
            AddChild(sphere);
            _bodyMeshes[body.Id] = sphere;

            // Moon orbit rings around homeworld
            if (body.Parent is { IsHomeworld: true } && body.Orbit is { } moonOrbit)
            {
                var pts = OrbitSolver.SampleOrbitPositions(moonOrbit, 0.0, double.PositiveInfinity, 128);
                var line = BuildLineMesh(pts, Vector3d.Zero, new Color(0.45f, 0.50f, 0.62f, 0.65f));
                AddChild(line);
                _bodyOrbitLines[body.Id] = line;
            }
        }

        _vesselIcon = CreateMarkerSphere(0.75f, new Color(0.35f, 1.0f, 0.55f));
        _apMarker = CreateMarkerSphere(0.65f, new Color(0.28f, 0.72f, 1.0f));
        _peMarker = CreateMarkerSphere(0.65f, new Color(1.0f, 0.72f, 0.20f));
        _maneuverMarker = CreateMarkerSphere(0.85f, new Color(0.35f, 0.55f, 1.0f));
        _maneuverMarker.Visible = false;
        _impactMarker = CreateMarkerSphere(0.70f, new Color(1.0f, 0.22f, 0.18f));
        _impactMarker.Visible = false;

        AddChild(_vesselIcon);
        AddChild(_apMarker);
        AddChild(_peMarker);
        AddChild(_maneuverMarker);
        AddChild(_impactMarker);

        BuildMapPlannerUi();
    }

    public void SetMapActive(bool active)
    {
        Visible = active;
        _mapUi.Visible = active;
        MapCamera.Current = active;
    }

    public void HandleMapInput(InputEvent @event)
    {
        if (!Visible) return;

        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Right)
            {
                _dragging = mb.Pressed;
                _lastMouse = mb.Position;
            }
            else if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                _camDist = Mathf.Clamp(_camDist * 0.85f, 10.0f, 2200.0f);
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                _camDist = Mathf.Clamp(_camDist * 1.18f, 10.0f, 2200.0f);
            }
        }
        else if (@event is InputEventMouseMotion mm && _dragging)
        {
            Vector2 d = mm.Position - _lastMouse;
            _lastMouse = mm.Position;
            _camYaw -= d.X * 0.008f;
            _camPitch = Mathf.Clamp(_camPitch + d.Y * 0.008f, -1.45f, 1.45f);
        }
    }

    /// <summary>
    /// Refreshes map body positions, multi-patch PatchedConics trajectories, Ap/Pe markers, and Closest Approach readout.
    /// </summary>
    public void UpdateMapState(
        string vesselBodyId,
        Vector3d vesselRelPos,
        Vector3d vesselRelVel,
        double ut,
        ManeuverNode? activeNode,
        List<ConicPatch> patches)
    {
        _lastUt = ut;
        _lastVesselBodyId = vesselBodyId;
        _currentNode = activeNode;

        var homeworld = _system.Homeworld;
        var (homeHelioPos, _) = homeworld.GetHeliocentricStateAt(ut);

        // Place every body relative to Aurelia (Homeworld) in Map Space
        foreach (var (id, mesh) in _bodyMeshes)
        {
            var body = _system.GetBody(id);
            var (helioPos, _) = body.GetHeliocentricStateAt(ut);
            Vector3d relHome = helioPos - homeHelioPos;
            mesh.Position = (relHome * MapScale).ToGodot();
        }

        // Vessel position in map space
        var vesselBody = _system.GetBody(vesselBodyId);
        var (vbHelio, _) = vesselBody.GetHeliocentricStateAt(ut);
        Vector3d vesselMapWorld = (vbHelio - homeHelioPos) + vesselRelPos;
        _vesselIcon.Position = (vesselMapWorld * MapScale).ToGodot();

        // Update focus camera around selected body (or vessel)
        Vector3 focusCenter = FocusBodyId == "vessel"
            ? _vesselIcon.Position
            : (_bodyMeshes.TryGetValue(FocusBodyId, out var fm) ? fm.Position : Vector3.Zero);

        float cx = _camDist * MathF.Cos(_camPitch) * MathF.Sin(_camYaw);
        float cy = _camDist * MathF.Sin(_camPitch);
        float cz = _camDist * MathF.Cos(_camPitch) * MathF.Cos(_camYaw);
        MapCamera.Position = focusCenter + new Vector3(cx, cy, cz);
        MapCamera.LookAt(focusCenter, Vector3.Up);

        if (!Visible)
            return;

        // Rebuild patched conic trajectory curves
        foreach (Node c in _patchLinesRoot.GetChildren()) c.QueueFree();

        if (patches.Count > 0)
        {
            _lastOrbit = patches[0].Elements;

            // Place Ap and Pe markers on first elliptical patch
            if (_lastOrbit.IsElliptical)
            {
                double tPe = OrbitSolver.GetNextTimeAtTrueAnomaly(_lastOrbit, 0.0, ut);
                double tAp = OrbitSolver.GetNextTimeAtTrueAnomaly(_lastOrbit, System.Math.PI, ut);
                Vector3d bodyOffset = vbHelio - homeHelioPos;

                if (!double.IsNaN(tPe))
                {
                    var (pePos, _) = OrbitSolver.ToStateVectors(_lastOrbit, tPe);
                    _peMarker.Visible = true;
                    _peMarker.Position = ((bodyOffset + pePos) * MapScale).ToGodot();
                }
                if (!double.IsNaN(tAp))
                {
                    var (apPos, _) = OrbitSolver.ToStateVectors(_lastOrbit, tAp);
                    _apMarker.Visible = true;
                    _apMarker.Position = ((bodyOffset + apPos) * MapScale).ToGodot();
                }
            }
            else
            {
                _apMarker.Visible = false;
                _peMarker.Visible = false;
            }
        }

        // Draw each conic patch color-coded by type (Current=Cyan, Post-Maneuver=Orange, Moon Encounter=Lime)
        for (int i = 0; i < patches.Count; i++)
        {
            var patch = patches[i];
            var pBody = _system.GetBody(patch.BodyId);
            double refTime = double.IsFinite(patch.EndUt) ? 0.5 * (patch.StartUt + patch.EndUt) : ut;
            var (pbHelio, _) = pBody.GetHeliocentricStateAt(refTime);
            Vector3d bodyOffset = pbHelio - homeHelioPos;

            Color lineCol = patch.BodyId != vesselBodyId
                ? new Color(0.35f, 1.0f, 0.42f) // Encountered Moon/Body SoI!
                : patch.IsPostManeuver
                    ? new Color(1.0f, 0.62f, 0.16f) // Post-maneuver burn path
                    : new Color(0.22f, 0.80f, 1.0f); // Current trajectory

            var pts = OrbitSolver.SampleOrbitPositions(patch.Elements, patch.StartUt, patch.EndUt, 96);
            _patchLinesRoot.AddChild(BuildLineMesh(pts, bodyOffset, lineCol));
        }

        // Maneuver marker & encounter readout
        if (activeNode is not null && patches.Count > 0)
        {
            var (nodePos, _) = OrbitSolver.ToStateVectors(patches[0].Elements, activeNode.BurnUt);
            _maneuverMarker.Visible = true;
            _maneuverMarker.Position = (((vbHelio - homeHelioPos) + nodePos) * MapScale).ToGodot();
            _nodeTimeLabel.Text = $"Burn in T-{SimMathBridge.FormatDuration(activeNode.BurnUt - ut)}  |  Δv {activeNode.TotalDeltaV:F1} m/s";
        }
        else
        {
            _maneuverMarker.Visible = false;
            _nodeTimeLabel.Text = "No active Maneuver Node";
        }

        // Check encounter or closest approach to target moon
        var encPatch = patches.FirstOrDefault(p => string.Equals(p.BodyId, TargetBodyId, StringComparison.OrdinalIgnoreCase));
        if (encPatch is not null)
        {
            var target = _system.GetBody(TargetBodyId);
            double encPe = encPatch.Elements.PeriapsisAltitude(target.RadiusMeters);
            _encounterLabel.Text = $"★ {target.Name.ToUpper()} ENCOUNTER!  Pe Alt: {SimMathBridge.FormatDistance(encPe)}";
            _encounterLabel.AddThemeColorOverride("font_color", new Color(0.40f, 1.0f, 0.48f));
        }
        else if (_system.TryGetBody(TargetBodyId, out var target) && patches.Count > 0)
        {
            // Evaluate closest approach on last Aurelia-frame patch (including post-maneuver!)
            var checkPatch = patches.LastOrDefault(p => p.BodyId == target.ParentId) ?? patches[0];
            double endSearch = double.IsFinite(checkPatch.EndUt)
                ? checkPatch.EndUt
                : checkPatch.StartUt + (checkPatch.Elements.IsElliptical ? checkPatch.Elements.OrbitalPeriod : 30_000.0);

            var ca = PatchedConics.FindClosestApproach(checkPatch.Elements, target, checkPatch.StartUt, endSearch, 90);
            _encounterLabel.Text = ca.Found
                ? $"Target {target.Name} Closest Approach: {SimMathBridge.FormatDistance(ca.DistanceMeters)} (SoI {SimMathBridge.FormatDistance(target.SphereOfInfluenceRadius)})"
                : $"Target {target.Name}: No approach in patch";
            _encounterLabel.AddThemeColorOverride("font_color", new Color(0.84f, 0.90f, 0.98f));
        }

        // Transfer Window Planner mod readout for target Moon
        if (vesselBody.IsHomeworld && _system.TryGetBody(TargetBodyId, out var moonTarget) && moonTarget.ParentId == vesselBody.Id)
        {
            var tw = TrajectoryPredictor.ComputeMoonTransferWindow(vesselBody, moonTarget, vesselRelPos, ut);
            _lastTransferWindow = tw;
            _transferWindowLabel.Text =
                $"TRANSFER ({tw.TargetBodyName}): Phase {tw.CurrentPhaseAngleDeg:F0}° (Opt {tw.OptimalPhaseAngleDeg:F0}°)\n" +
                $"Window: T-{SimMathBridge.FormatDuration(tw.TimeToWindowSeconds)} | Eject {tw.EjectionDeltaVMs:F0} m/s | Cap {tw.CaptureDeltaVMs:F0} m/s";
        }
        else
        {
            _lastTransferWindow = null;
            _transferWindowLabel.Text = "Transfer Window Planner: Orbit Aurelia to compute lunar windows";
        }
    }

    public void UpdateMapImpactMarker(string vesselBodyId, LandingPrediction? prediction, double ut)
    {
        if (_impactMarker is null || prediction is not { WillImpact: true })
        {
            if (_impactMarker is not null) _impactMarker.Visible = false;
            return;
        }
        var home = _system.Homeworld;
        var (homeHelio, _) = home.GetHeliocentricStateAt(ut);
        var vBody = _system.GetBody(vesselBodyId);
        var (vbHelio, _) = vBody.GetHeliocentricStateAt(ut);
        Vector3d impInertial = vBody.RotateToInertial(prediction.ImpactPositionBodyFixed, ut);
        _impactMarker.Visible = true;
        _impactMarker.Position = (((vbHelio - homeHelio) + impInertial) * MapScale).ToGodot();
    }

    private void BuildMapPlannerUi()
    {
        _mapUi = new CanvasLayer { Layer = 5, Visible = false };
        AddChild(_mapUi);

        var panel = new PanelContainer
        {
            Position = new Vector2(12, 470),
            CustomMinimumSize = new Vector2(375, 415)
        };
        var sb = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.08f, 0.14f, 0.92f),
            BorderColor = new Color(0.32f, 0.56f, 0.96f, 0.75f),
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 10,
            ContentMarginBottom = 10
        };
        panel.AddThemeStyleboxOverride("panel", sb);
        _mapUi.AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 6);
        panel.AddChild(vbox);

        var hdr = new Label { Text = "3D MAP, TRANSFER PLANNER & ALARMS" };
        hdr.AddThemeFontSizeOverride("font_size", 14);
        vbox.AddChild(hdr);

        // Camera Focus & Target Row
        var focusRow = new HBoxContainer();
        focusRow.AddChild(new Label { Text = "Focus:" });
        focusRow.AddChild(Btn("Aurelia", () => { FocusBodyId = "aurelia"; _camDist = 160f; }));
        focusRow.AddChild(Btn("Selene", () => { FocusBodyId = "selene"; _camDist = 42f; }));
        focusRow.AddChild(Btn("Mintaka", () => { FocusBodyId = "mintaka"; _camDist = 28f; }));
        focusRow.AddChild(Btn("Vessel", () => { FocusBodyId = "vessel"; _camDist = 35f; }));
        vbox.AddChild(focusRow);

        var targetRow = new HBoxContainer();
        targetRow.AddChild(new Label { Text = "Target:" });
        targetRow.AddChild(Btn("Selene (Moon)", () => TargetBodyId = "selene"));
        targetRow.AddChild(Btn("Mintaka (Outer)", () => TargetBodyId = "mintaka"));
        vbox.AddChild(targetRow);

        _encounterLabel = new Label { Text = "Target: Selene", AutowrapMode = TextServer.AutowrapMode.Word };
        _encounterLabel.AddThemeFontSizeOverride("font_size", 12);
        vbox.AddChild(_encounterLabel);

        _transferWindowLabel = new Label { Text = "Transfer Window: Computing...", AutowrapMode = TextServer.AutowrapMode.Word };
        _transferWindowLabel.AddThemeFontSizeOverride("font_size", 11);
        _transferWindowLabel.AddThemeColorOverride("font_color", new Color(0.65f, 0.94f, 0.78f));
        vbox.AddChild(_transferWindowLabel);

        // Kerbal Alarm Clock quick-set buttons
        var alarmRow = new HBoxContainer();
        alarmRow.AddChild(Btn("⏰ Alarm: Window", () =>
        {
            if (_lastTransferWindow is { TimeToWindowSeconds: > 35.0 } tw)
            {
                Autoload.GameSession.Instance.Alarms.AddAlarm(
                    $"{tw.TargetBodyName} Transfer Window",
                    SimCore.Career.AlarmType.TransferWindow,
                    _lastUt + tw.TimeToWindowSeconds,
                    leadMarginSeconds: 30.0);
                Autoload.GameSession.Instance.SaveCareerToDisk();
                _nodeTimeLabel.Text = $"⏰ Alarm set for {tw.TargetBodyName} Window!";
            }
        }));
        alarmRow.AddChild(Btn("⏰ Alarm: Node", () =>
        {
            if (_currentNode is not null && _currentNode.BurnUt > _lastUt + 20.0)
            {
                Autoload.GameSession.Instance.Alarms.AddAlarm(
                    $"Maneuver Burn ({_currentNode.TotalDeltaV:F0} m/s)",
                    SimCore.Career.AlarmType.ManeuverNode,
                    _currentNode.BurnUt,
                    leadMarginSeconds: 25.0);
                Autoload.GameSession.Instance.SaveCareerToDisk();
                _nodeTimeLabel.Text = "⏰ Alarm set for Maneuver Node (T-25s)!";
            }
        }));
        vbox.AddChild(alarmRow);

        vbox.AddChild(new HSeparator());

        // Node Creation / Deletion
        var createRow = new HBoxContainer();
        createRow.AddChild(Btn("+ Node (+90s)", () => CreateNodeAt(_lastUt + 90.0)));
        createRow.AddChild(Btn("+ At Ap", CreateNodeAtAp));
        createRow.AddChild(Btn("+ At Pe", CreateNodeAtPe));
        createRow.AddChild(Btn("Clear", ClearNode));
        vbox.AddChild(createRow);

        _nodeTimeLabel = new Label { Text = "No active Maneuver Node" };
        _nodeTimeLabel.AddThemeFontSizeOverride("font_size", 12);
        vbox.AddChild(_nodeTimeLabel);

        var timeRow = new HBoxContainer();
        timeRow.AddChild(Btn("-60s", () => ShiftNodeTime(-60)));
        timeRow.AddChild(Btn("-10s", () => ShiftNodeTime(-10)));
        timeRow.AddChild(Btn("+10s", () => ShiftNodeTime(+10)));
        timeRow.AddChild(Btn("+60s", () => ShiftNodeTime(+60)));
        timeRow.AddChild(Btn("+1 Orbit", () => ShiftNodeTime(_lastOrbit.IsElliptical ? _lastOrbit.OrbitalPeriod : 600.0)));
        vbox.AddChild(timeRow);

        // 6-Axis Burn Sliders / SpinBoxes (Prograde/Retro, Normal/Anti, Radial Out/In)
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 8);
        vbox.AddChild(grid);

        grid.AddChild(new Label { Text = "Prograde / Retro (m/s):" });
        _proSpin = new SpinBox { MinValue = -3500, MaxValue = 3500, Step = 5, Value = 0 };
        _proSpin.ValueChanged += _ => ApplySpinValuesToNode();
        grid.AddChild(_proSpin);

        grid.AddChild(new Label { Text = "Normal / Anti-Nrm (m/s):" });
        _nrmSpin = new SpinBox { MinValue = -2000, MaxValue = 2000, Step = 5, Value = 0 };
        _nrmSpin.ValueChanged += _ => ApplySpinValuesToNode();
        grid.AddChild(_nrmSpin);

        grid.AddChild(new Label { Text = "Radial Out / In (m/s):" });
        _radSpin = new SpinBox { MinValue = -2000, MaxValue = 2000, Step = 5, Value = 0 };
        _radSpin.ValueChanged += _ => ApplySpinValuesToNode();
        grid.AddChild(_radSpin);
    }

    private bool CanPlanManeuvers()
    {
        var session = Autoload.GameSession.Instance;
        if (session is null || session.Facilities.CanUseManeuverNodes(session.Mode))
            return true;

        _nodeTimeLabel.Text = "🔒 Upgrade Tracking Station to L2 for Maneuver Nodes";
        _nodeTimeLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.56f, 0.42f));
        return false;
    }

    private void CreateNodeAt(double burnUt)
    {
        if (!CanPlanManeuvers())
            return;
        _nodeTimeLabel.AddThemeColorOverride("font_color", Colors.White);
        _currentNode = new ManeuverNode { BurnUt = burnUt };
        SyncSpinsFromNode();
        OnManeuverChanged?.Invoke(_currentNode);
    }

    private void CreateNodeAtAp()
    {
        double tAp = OrbitSolver.GetNextTimeAtTrueAnomaly(_lastOrbit, System.Math.PI, _lastUt + 5.0);
        CreateNodeAt(double.IsNaN(tAp) ? _lastUt + 90.0 : tAp);
    }

    private void CreateNodeAtPe()
    {
        double tPe = OrbitSolver.GetNextTimeAtTrueAnomaly(_lastOrbit, 0.0, _lastUt + 5.0);
        CreateNodeAt(double.IsNaN(tPe) ? _lastUt + 90.0 : tPe);
    }

    private void ClearNode()
    {
        _currentNode = null;
        SyncSpinsFromNode();
        OnManeuverChanged?.Invoke(null);
    }

    private void ShiftNodeTime(double dt)
    {
        if (_currentNode is null) return;
        _currentNode.BurnUt = System.Math.Max(_lastUt + 5.0, _currentNode.BurnUt + dt);
        OnManeuverChanged?.Invoke(_currentNode);
    }

    private void ApplySpinValuesToNode()
    {
        if (_suppressSpinEvents) return;
        if (!CanPlanManeuvers())
        {
            SyncSpinsFromNode();
            return;
        }
        _currentNode ??= new ManeuverNode { BurnUt = _lastUt + 90.0 };
        _currentNode.ProgradeDeltaV = _proSpin.Value;
        _currentNode.NormalDeltaV = _nrmSpin.Value;
        _currentNode.RadialDeltaV = _radSpin.Value;
        OnManeuverChanged?.Invoke(_currentNode);
    }

    private void SyncSpinsFromNode()
    {
        _suppressSpinEvents = true;
        _proSpin.Value = _currentNode?.ProgradeDeltaV ?? 0.0;
        _nrmSpin.Value = _currentNode?.NormalDeltaV ?? 0.0;
        _radSpin.Value = _currentNode?.RadialDeltaV ?? 0.0;
        _suppressSpinEvents = false;
    }

    private static MeshInstance3D BuildLineMesh(Vector3d[] bodyRelPoints, Vector3d bodyOffset, Color color)
    {
        var im = new ImmediateMesh();
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = color
        };
        im.SurfaceBegin(Mesh.PrimitiveType.LineStrip, mat);
        foreach (var pt in bodyRelPoints)
            im.SurfaceAddVertex(((bodyOffset + pt) * MapScale).ToGodot());
        im.SurfaceEnd();

        return new MeshInstance3D
        {
            Mesh = im,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    private static MeshInstance3D CreateMarkerSphere(float radius, Color color)
    {
        var mat = new StandardMaterial3D
        {
            AlbedoColor = color,
            EmissionEnabled = true,
            Emission = color,
            EmissionEnergyMultiplier = 1.6f,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        return new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = radius, Height = radius * 2f },
            MaterialOverride = mat
        };
    }

    private static Button Btn(string text, Action onClick)
    {
        var b = new Button { Text = text };
        b.AddThemeFontSizeOverride("font_size", 11);
        b.Pressed += onClick;
        return b;
    }
}
