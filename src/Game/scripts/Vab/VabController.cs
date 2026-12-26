using Apogee.Game.Autoload;
using Apogee.Game.Bridge;
using Apogee.Game.Visuals;
using Apogee.SimCore.Career;
using Apogee.SimCore.Math;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Vab;

/// <summary>
/// Full 3D Vehicle Assembly Building (VAB) editor:
/// - Categorized data-driven Part Palette (32 parts, locked/unlocked by R&amp;D Tech Tree in Career/Science)
/// - Stack Above / Stack Below / Radial Symmetry (1x..8x) attachment + vertical radial offset
/// - Live 3D CoM, CoT, and CoL overlay markers
/// - Interactive Staging Stack with live stage-by-stage Delta-V, TWR, and Career Facility Limit validation
/// - Undo/Redo, .craft.json save/load, Flea-1 &amp; starter presets, and direct Launch to Aurelia Pad/Runway
/// </summary>
public partial class VabController : Node3D
{
    private VesselGraph _craft = null!;
    private string? _selectedPartId;
    private string _activeCategory = "All";
    private string _attachMode = "StackBelow"; // StackBelow | StackAbove | Radial
    private int _symmetryCount = 2;
    private double _radialVerticalOffset = 0.0;
    private int _newPartStage = 0;

    private bool _showMarkers = true;
    private readonly Stack<string> _undoStack = new();

    // 3D scene nodes
    private Node3D _vesselRoot = null!;
    private Node3D _markersRoot = null!;
    private Camera3D _camera = null!;
    private float _camYaw = 0.55f;
    private float _camPitch = 0.22f;
    private float _camDist = 14.0f;
    private float _camHeight = 2.0f;
    private bool _orbitDragging;
    private Vector2 _lastMouse;

    // UI references
    private LineEdit _craftNameEdit = null!;
    private VBoxContainer _paletteList = null!;
    private VBoxContainer _stageList = null!;
    private VBoxContainer _partTreeList = null!;
    private Label _summaryLabel = null!;
    private Label _limitsLabel = null!;
    private Label _contractsReminderLabel = null!;
    private Label _statusLabel = null!;
    private Label _selectedPartLabel = null!;
    private Button _launchBtn = null!;
    private OptionButton _attachModeOption = null!;
    private OptionButton _symmetryOption = null!;
    private OptionButton _subassemblyOption = null!;
    private List<(string Name, string FullPath)> _subassemblyPaths = [];
    private SpinBox _stageSpin = null!;
    private SpinBox _radialYSpin = null!;

    private readonly Dictionary<string, PartMeshFactory.PartVisualHandles> _visuals = new();

    public override void _Ready()
    {
        var session = GameSession.Instance;
        _craft = session.ActiveCraft?.Clone()
            ?? (session.Mode == GameMode.Career
                ? StarterCraftFactory.CreateFleaStarter(session.PartRegistry)
                : StarterCraftFactory.CreateOrbiter1(session.PartRegistry));
        _selectedPartId = _craft.RootPartId;
        _newPartStage = _craft.MaxStageIndex;

        BuildHangarEnvironment();
        BuildEditorUi();
        RebuildVesselVisualsAndStats();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Right)
            {
                _orbitDragging = mb.Pressed;
                _lastMouse = mb.Position;
            }
            else if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                _camDist = Mathf.Clamp(_camDist * 0.88f, 3.0f, 65.0f);
                UpdateCameraTransform();
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                _camDist = Mathf.Clamp(_camDist * 1.12f, 3.0f, 65.0f);
                UpdateCameraTransform();
            }
        }
        else if (@event is InputEventMouseMotion mm && _orbitDragging)
        {
            Vector2 d = mm.Position - _lastMouse;
            _lastMouse = mm.Position;
            _camYaw -= d.X * 0.008f;
            _camPitch = Mathf.Clamp(_camPitch + d.Y * 0.008f, -1.1f, 1.25f);
            UpdateCameraTransform();
        }
        else if (@event is InputEventKey key && key.Pressed)
        {
            if (key.Keycode == Key.Z && key.CtrlPressed)
                PerformUndo();
            else if (key.Keycode == Key.Delete)
                DeleteSelectedPart();
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (Input.IsKeyPressed(Key.W) && GetViewport().GuiGetFocusOwner() is not LineEdit)
        {
            _camHeight = Mathf.Clamp(_camHeight + dt * 7.5f, -20f, 35f);
            UpdateCameraTransform();
        }
        if (Input.IsKeyPressed(Key.S) && GetViewport().GuiGetFocusOwner() is not LineEdit)
        {
            _camHeight = Mathf.Clamp(_camHeight - dt * 7.5f, -20f, 35f);
            UpdateCameraTransform();
        }
    }

    private void BuildHangarEnvironment()
    {
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.10f, 0.13f, 0.18f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.55f, 0.62f, 0.72f),
            AmbientLightEnergy = 0.65f
        };
        AddChild(new WorldEnvironment { Environment = env });

        AddChild(new DirectionalLight3D
        {
            LightEnergy = 1.65f,
            RotationDegrees = new Vector3(-42f, 38f, 0f)
        });
        AddChild(new DirectionalLight3D
        {
            LightEnergy = 0.55f,
            LightColor = new Color(0.75f, 0.85f, 1.0f),
            RotationDegrees = new Vector3(-20f, -135f, 0f)
        });

        // Stylized hangar floor + launch ring
        var floorMat = PartMeshFactory.CreateMaterial(new Color(0.18f, 0.21f, 0.26f), 0.2f, 0.8f);
        AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 24f, BottomRadius = 24f, Height = 0.4f, RadialSegments = 48 },
            MaterialOverride = floorMat,
            Position = new Vector3(0, -12.2f, 0)
        });
        var ringMat = PartMeshFactory.CreateMaterial(new Color(0.92f, 0.72f, 0.12f), 0.3f, 0.5f);
        AddChild(new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 5.4f, OuterRadius = 5.8f },
            MaterialOverride = ringMat,
            Position = new Vector3(0, -11.98f, 0)
        });

        _vesselRoot = new Node3D { Name = "VesselRoot" };
        AddChild(_vesselRoot);

        _markersRoot = new Node3D { Name = "OverlayMarkers" };
        AddChild(_markersRoot);

        _camera = new Camera3D { Fov = 50.0f };
        AddChild(_camera);
        UpdateCameraTransform();
    }

    private void UpdateCameraTransform()
    {
        if (_camera is null) return;
        var target = new Vector3(0, _camHeight, 0);
        float x = _camDist * MathF.Cos(_camPitch) * MathF.Sin(_camYaw);
        float y = _camDist * MathF.Sin(_camPitch);
        float z = _camDist * MathF.Cos(_camPitch) * MathF.Cos(_camYaw);
        _camera.Position = target + new Vector3(x, y, z);
        _camera.LookAt(target, Vector3.Up);
    }

    private void BuildEditorUi()
    {
        var canvas = new CanvasLayer();
        AddChild(canvas);

        // Top toolbar
        var topBar = CreatePanel(new Vector2(0, 0), new Vector2(1600, 56), new Color(0.06f, 0.08f, 0.13f, 0.94f));
        topBar.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        canvas.AddChild(topBar);

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 10);
        topBar.AddChild(topRow);

        AddBtn(topRow, "← Space Center", () => GameSession.Instance.GoToSpaceCenter());
        AddBtn(topRow, "R&D", () => GameSession.Instance.GoToMissionControl(1));

        _craftNameEdit = new LineEdit { Text = _craft.Name, CustomMinimumSize = new Vector2(165, 32) };
        _craftNameEdit.TextChanged += txt => _craft.Name = string.IsNullOrWhiteSpace(txt) ? "Untitled" : txt;
        topRow.AddChild(_craftNameEdit);

        AddBtn(topRow, "Pod", ResetToPod);
        AddBtn(topRow, "Flea-1", () => LoadPreset("flea"));
        AddBtn(topRow, "Hopper", () => LoadPreset("hopper"));
        AddBtn(topRow, "Orbiter", () => LoadPreset("orbiter"));
        AddBtn(topRow, "Docking", () => LoadPreset("docking"));
        AddBtn(topRow, "Lander", () => LoadPreset("lander"));
        AddBtn(topRow, "AeroJet", () => LoadPreset("jet"));
        AddBtn(topRow, "IonScan", () => LoadPreset("scansat"));
        AddBtn(topRow, "Undo", PerformUndo);
        AddBtn(topRow, "Save", SaveCurrentCraft);

        var sphBtn = new CheckButton { Text = "SPH Runway", ButtonPressed = GameSession.Instance.LaunchFromRunway };
        sphBtn.Toggled += on =>
        {
            GameSession.Instance.LaunchFromRunway = on;
            if (_launchBtn is not null)
                _launchBtn.Text = on ? "LAUNCH RUNWAY  ✈" : "LAUNCH TO PAD  ▶";
        };
        topRow.AddChild(sphBtn);

        var markerBtn = new CheckButton { Text = "CoM/CoT/CoL", ButtonPressed = _showMarkers };
        markerBtn.Toggled += on => { _showMarkers = on; _markersRoot.Visible = on; };
        topRow.AddChild(markerBtn);

        topRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        _launchBtn = AddBtn(
            topRow,
            GameSession.Instance.LaunchFromRunway ? "LAUNCH RUNWAY  ✈" : "LAUNCH TO PAD  ▶",
            AttemptLaunch);
        _launchBtn.Modulate = new Color(0.45f, 1.0f, 0.55f);

        // Left Panel: Part Palette & Attachment Options
        var leftPanel = CreatePanel(new Vector2(12, 66), new Vector2(360, 820), new Color(0.06f, 0.09f, 0.14f, 0.90f));
        canvas.AddChild(leftPanel);

        var leftVBox = new VBoxContainer();
        leftVBox.AddThemeConstantOverride("separation", 8);
        leftPanel.AddChild(leftVBox);

        var palTitle = new Label { Text = "PART PALETTE (Click part to attach)" };
        palTitle.AddThemeFontSizeOverride("font_size", 15);
        leftVBox.AddChild(palTitle);

        // Category filter buttons
        var catWrap = new HFlowContainer();
        string[] cats = ["All", "Command", "Fuel", "Propulsion", "Control", "Structural", "Aero", "Thermal", "Utility", "Science"];
        foreach (string c in cats)
        {
            string captured = c;
            AddBtn(catWrap, c, () => { _activeCategory = captured; RefreshPartPalette(); });
        }
        leftVBox.AddChild(catWrap);

        // Attachment settings
        var attachGrid = new GridContainer { Columns = 2 };
        attachGrid.AddThemeConstantOverride("h_separation", 8);
        attachGrid.AddThemeConstantOverride("v_separation", 4);
        leftVBox.AddChild(attachGrid);

        attachGrid.AddChild(new Label { Text = "Attach Mode:" });
        _attachModeOption = new OptionButton();
        _attachModeOption.AddItem("Stack Below");
        _attachModeOption.AddItem("Stack Above");
        _attachModeOption.AddItem("Radial Symmetry");
        _attachModeOption.ItemSelected += idx => _attachMode = idx switch { 1 => "StackAbove", 2 => "Radial", _ => "StackBelow" };
        attachGrid.AddChild(_attachModeOption);

        attachGrid.AddChild(new Label { Text = "Symmetry:" });
        _symmetryOption = new OptionButton();
        int[] symChoices = [1, 2, 3, 4, 6, 8];
        foreach (int s in symChoices) _symmetryOption.AddItem($"{s}x");
        _symmetryOption.Selected = 1; // 2x default
        _symmetryOption.ItemSelected += idx => _symmetryCount = symChoices[(int)idx];
        attachGrid.AddChild(_symmetryOption);

        attachGrid.AddChild(new Label { Text = "Radial Y Offset:" });
        _radialYSpin = new SpinBox { MinValue = -3.0, MaxValue = 3.0, Step = 0.1, Value = 0.0 };
        _radialYSpin.ValueChanged += v => _radialVerticalOffset = v;
        attachGrid.AddChild(_radialYSpin);

        attachGrid.AddChild(new Label { Text = "Assign Stage:" });
        _stageSpin = new SpinBox { MinValue = 0, MaxValue = 12, Step = 1, Value = _newPartStage };
        _stageSpin.ValueChanged += v => _newPartStage = (int)v;
        attachGrid.AddChild(_stageSpin);

        leftVBox.AddChild(new HSeparator());

        var palScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _paletteList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _paletteList.AddThemeConstantOverride("separation", 6);
        palScroll.AddChild(_paletteList);
        leftVBox.AddChild(palScroll);

        // Right Panel: Engineer Δv Report, Part Tree Selection, Staging Stack
        var rightPanel = CreatePanel(new Vector2(1218, 66), new Vector2(370, 820), new Color(0.06f, 0.09f, 0.14f, 0.90f));
        rightPanel.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        rightPanel.OffsetLeft = -382;
        rightPanel.OffsetRight = -12;
        rightPanel.OffsetTop = 66;
        rightPanel.OffsetBottom = 886;
        canvas.AddChild(rightPanel);

        var rightVBox = new VBoxContainer();
        rightVBox.AddThemeConstantOverride("separation", 8);
        rightPanel.AddChild(rightVBox);

        var engTitle = new Label { Text = "ENGINEER REPORT & STAGING" };
        engTitle.AddThemeFontSizeOverride("font_size", 15);
        rightVBox.AddChild(engTitle);

        _summaryLabel = new Label { Text = "Computing...", AutowrapMode = TextServer.AutowrapMode.Word };
        _summaryLabel.AddThemeFontSizeOverride("font_size", 12);
        _summaryLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.95f, 0.80f));
        rightVBox.AddChild(_summaryLabel);

        _limitsLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Word };
        _limitsLabel.AddThemeFontSizeOverride("font_size", 12);
        rightVBox.AddChild(_limitsLabel);

        _contractsReminderLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Word };
        _contractsReminderLabel.AddThemeFontSizeOverride("font_size", 11);
        _contractsReminderLabel.AddThemeColorOverride("font_color", new Color(0.72f, 0.88f, 1.0f));
        rightVBox.AddChild(_contractsReminderLabel);

        _selectedPartLabel = new Label { Text = "Selected: None", AutowrapMode = TextServer.AutowrapMode.Word };
        _selectedPartLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.88f, 0.48f));
        rightVBox.AddChild(_selectedPartLabel);

        var selRow = new HBoxContainer();
        AddBtn(selRow, "Stage ▲", () => AdjustSelectedPartStage(+1));
        AddBtn(selRow, "Stage ▼", () => AdjustSelectedPartStage(-1));
        AddBtn(selRow, "Delete Subtree", DeleteSelectedPart);
        rightVBox.AddChild(selRow);

        // TweakScale mod: rescale selected part (diameter, mass, fuel, thrust, cost)
        var scaleRow = new HBoxContainer();
        var scaleLbl = new Label { Text = "TweakScale:" };
        scaleLbl.AddThemeFontSizeOverride("font_size", 11);
        scaleRow.AddChild(scaleLbl);
        AddBtn(scaleRow, "0.625x", () => SetSelectedPartScale(0.625));
        AddBtn(scaleRow, "1.0x", () => SetSelectedPartScale(1.0));
        AddBtn(scaleRow, "1.5x", () => SetSelectedPartScale(1.5));
        AddBtn(scaleRow, "2.0x", () => SetSelectedPartScale(2.0));
        rightVBox.AddChild(scaleRow);

        // VAB Subassemblies: save reusable boosters & bolt them below any selected part
        var subRow = new HBoxContainer();
        AddBtn(subRow, "Save Sub", SaveSelectedSubassembly);
        _subassemblyOption = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        subRow.AddChild(_subassemblyOption);
        AddBtn(subRow, "+Attach", AttachSelectedSubassembly);
        rightVBox.AddChild(subRow);

        rightVBox.AddChild(new HSeparator());

        var stageHdr = new Label { Text = "STAGES (High → Low Firing Order)" };
        stageHdr.AddThemeFontSizeOverride("font_size", 13);
        rightVBox.AddChild(stageHdr);

        var stageScroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 175) };
        _stageList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        stageScroll.AddChild(_stageList);
        rightVBox.AddChild(stageScroll);

        rightVBox.AddChild(new HSeparator());

        var treeHdr = new Label { Text = "VESSEL PARTS (Click to select parent)" };
        treeHdr.AddThemeFontSizeOverride("font_size", 13);
        rightVBox.AddChild(treeHdr);

        var treeScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _partTreeList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        treeScroll.AddChild(_partTreeList);
        rightVBox.AddChild(treeScroll);

        _statusLabel = new Label { Text = "Right-Drag: Orbit • W/S: Height • Scroll: Zoom • Ctrl+Z: Undo" };
        _statusLabel.AddThemeFontSizeOverride("font_size", 12);
        _statusLabel.AddThemeColorOverride("font_color", new Color(0.72f, 0.78f, 0.86f));
        rightVBox.AddChild(_statusLabel);

        RefreshSubassemblyDropdown();
        RefreshPartPalette();
    }

    private void RefreshPartPalette()
    {
        foreach (Node child in _paletteList.GetChildren())
            child.QueueFree();

        var session = GameSession.Instance;
        var reg = session.PartRegistry;
        IEnumerable<PartDefinition> parts = _activeCategory == "All"
            ? reg.All.OrderBy(p => p.Category).ThenBy(p => p.Name)
            : reg.ByCategory(_activeCategory).OrderBy(p => p.Name);

        foreach (var def in parts)
        {
            var captured = def;
            bool unlocked = session.TechTree.IsPartUnlocked(def.Id, session.IsSandboxMode);
            string extra = def.Engine is { } eng
                ? $" | {eng.MaxThrustVacuumKN:F0} kN • Isp {eng.IspSeaLevel:F0}/{eng.IspVacuum:F0}s"
                : def.ResourceMassKg > 0
                    ? $" | Prop {SimMathBridge.FormatMass(def.ResourceMassKg)}"
                    : "";

            var btn = new Button
            {
                Text = unlocked
                    ? $"{def.Name}  (${def.CostFunds:N0})\n[{def.Category}] {SimMathBridge.FormatMass(def.WetMassKg)}{extra}"
                    : $"🔒 {def.Name} (Research in R&D)\n[{def.Category}] Locked in Career Mode",
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0, 44),
                Disabled = !unlocked
            };
            btn.AddThemeFontSizeOverride("font_size", 12);
            btn.Pressed += () => AttachPartFromPalette(captured);
            _paletteList.AddChild(btn);
        }
    }

    private void AttachPartFromPalette(PartDefinition def)
    {
        PushUndo();

        if (_craft.PartCount == 0)
        {
            var root = new PartInstance(def) { LocalPosition = Vector3d.Zero, StageIndex = _newPartStage };
            _craft.AddPart(root);
            _selectedPartId = root.InstanceId;
            RebuildVesselVisualsAndStats();
            return;
        }

        if (_selectedPartId is null || !_craft.TryGetPart(_selectedPartId, out var parent))
            parent = _craft.RootPart!;

        string mode = _attachMode;
        if (def.CanSurfaceAttach && !def.HasTopNode && !def.HasBottomNode)
            mode = "Radial";

        if (mode == "Radial")
        {
            var added = _craft.AttachRadialSymmetry(parent, def, _symmetryCount, _radialVerticalOffset, 0.0, _newPartStage);
            if (added.Count > 0)
                _selectedPartId = added[0].InstanceId;
            _statusLabel.Text = $"Attached {_symmetryCount}x {def.Name} radially to {parent.Definition.Name}.";
        }
        else if (mode == "StackAbove")
        {
            var added = _craft.AttachStackAbove(parent, def, _newPartStage);
            _selectedPartId = added.InstanceId;
            _statusLabel.Text = $"Stacked {def.Name} above {parent.Definition.Name}.";
        }
        else
        {
            var added = _craft.AttachStackBelow(parent, def, _newPartStage);
            _selectedPartId = added.InstanceId;
            _statusLabel.Text = $"Stacked {def.Name} below {parent.Definition.Name}.";
        }

        RebuildVesselVisualsAndStats();
    }

    private void AdjustSelectedPartStage(int delta)
    {
        if (_selectedPartId is null || !_craft.TryGetPart(_selectedPartId, out var part))
            return;
        PushUndo();
        int newStage = System.Math.Max(0, part.StageIndex + delta);
        part.StageIndex = newStage;
        if (part.SymmetryGroupId != 0)
        {
            foreach (var sym in _craft.Parts.Where(p => p.SymmetryGroupId == part.SymmetryGroupId))
                sym.StageIndex = newStage;
        }
        RebuildVesselVisualsAndStats();
    }

    private void DeleteSelectedPart()
    {
        if (_selectedPartId is null || string.Equals(_selectedPartId, _craft.RootPartId, StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "Cannot delete root part (use 'Pod' to start over).";
            return;
        }

        PushUndo();
        if (_craft.TryGetPart(_selectedPartId, out var part) && part.SymmetryGroupId != 0)
        {
            int grp = part.SymmetryGroupId;
            foreach (var sym in _craft.Parts.Where(p => p.SymmetryGroupId == grp).ToList())
                _craft.RemoveSubtree(sym.InstanceId);
        }
        else
        {
            _craft.RemoveSubtree(_selectedPartId);
        }

        _selectedPartId = _craft.RootPartId;
        RebuildVesselVisualsAndStats();
    }

    private void ResetToPod()
    {
        PushUndo();
        var reg = GameSession.Instance.PartRegistry;
        _craft = new VesselGraph { Name = "Custom Rocket" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        _craft.AddPart(pod);
        _selectedPartId = pod.InstanceId;
        _craftNameEdit.Text = _craft.Name;
        RebuildVesselVisualsAndStats();
    }

    private void LoadPreset(string preset)
    {
        PushUndo();
        var reg = GameSession.Instance.PartRegistry;
        _craft = preset switch
        {
            "flea" => StarterCraftFactory.CreateFleaStarter(reg),
            "hopper" => StarterCraftFactory.CreateHopper(reg),
            "lander" => StarterCraftFactory.CreateLunarLander(reg),
            "docking" => StarterCraftFactory.CreateOrbitalShuttle(reg),
            "jet" => StarterCraftFactory.CreateAeroDartJet(reg),
            "scansat" => StarterCraftFactory.CreateScanSatIonProbe(reg),
            _ => StarterCraftFactory.CreateOrbiter1(reg)
        };
        GameSession.Instance.LaunchFromRunway = preset == "jet";
        _selectedPartId = _craft.RootPartId;
        _craftNameEdit.Text = _craft.Name;
        _statusLabel.Text = $"Loaded preset '{_craft.Name}'.";
        RebuildVesselVisualsAndStats();
    }

    private void SetSelectedPartScale(double scale)
    {
        if (_selectedPartId is null || !_craft.TryGetPart(_selectedPartId, out var part))
            return;

        PushUndo();
        part.SetScaleFactor(scale);
        if (part.SymmetryGroupId != 0)
        {
            foreach (var sym in _craft.Parts.Where(p => p.SymmetryGroupId == part.SymmetryGroupId))
                sym.SetScaleFactor(scale);
        }
        _statusLabel.Text = $"TweakScale: Rescaled {part.Definition.Name} to {scale:0.###}x.";
        RebuildVesselVisualsAndStats();
    }

    private void SaveSelectedSubassembly()
    {
        if (_selectedPartId is null) return;
        string name = $"{_craft.Name}_Sub";
        var sub = _craft.ExtractSubtreeAsBlueprint(_selectedPartId, name);
        if (sub is null) return;

        string path = GameSession.Instance.SaveSubassemblyToDisk(sub);
        RefreshSubassemblyDropdown();
        _statusLabel.Text = $"Saved Subassembly ({sub.PartCount} parts) → {Path.GetFileName(path)}";
    }

    private void AttachSelectedSubassembly()
    {
        if (_subassemblyPaths.Count == 0 || _subassemblyOption.Selected < 0 || _subassemblyOption.Selected >= _subassemblyPaths.Count)
        {
            _statusLabel.Text = "No saved subassembly selected (click 'Save Sub' on any booster first).";
            return;
        }
        if (_selectedPartId is null || !_craft.TryGetPart(_selectedPartId, out var parent))
            parent = _craft.RootPart!;
        if (parent is null) return;

        PushUndo();
        var (subName, path) = _subassemblyPaths[_subassemblyOption.Selected];
        var sub = GameSession.Instance.LoadCraftFromDisk(path);
        var attached = _craft.AttachSubassemblyBelow(parent, sub);
        if (attached is not null)
        {
            _selectedPartId = attached.InstanceId;
            _statusLabel.Text = $"Attached Subassembly '{subName}' ({sub.PartCount} parts) below {parent.Definition.Name}.";
            RebuildVesselVisualsAndStats();
        }
    }

    private void RefreshSubassemblyDropdown()
    {
        _subassemblyOption.Clear();
        _subassemblyPaths = GameSession.Instance.ListSubassemblies();
        if (_subassemblyPaths.Count == 0)
        {
            _subassemblyOption.AddItem("(No Subassemblies)");
            return;
        }
        foreach (var (name, _) in _subassemblyPaths)
            _subassemblyOption.AddItem(name);
    }

    private void AttemptLaunch()
    {
        var session = GameSession.Instance;
        if (!session.ValidateCraftForLaunch(_craft, out string blockingReason))
        {
            _statusLabel.Text = $"LAUNCH BLOCKED: {blockingReason}";
            return;
        }
        session.LaunchCraft(_craft, session.LaunchFromRunway);
    }

    private void SaveCurrentCraft()
    {
        try
        {
            string path = GameSession.Instance.SaveCraftToDisk(_craft);
            _statusLabel.Text = $"Saved to {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Save failed: {ex.Message}";
        }
    }

    private void PushUndo()
    {
        _undoStack.Push(_craft.SerializeToJson());
    }

    private void PerformUndo()
    {
        if (_undoStack.Count == 0) return;
        string prev = _undoStack.Pop();
        _craft = VesselGraph.DeserializeFromJson(prev, GameSession.Instance.PartRegistry);
        _selectedPartId = _craft.RootPartId;
        _craftNameEdit.Text = _craft.Name;
        _statusLabel.Text = "Undid last edit.";
        RebuildVesselVisualsAndStats();
    }

    private void RebuildVesselVisualsAndStats()
    {
        var session = GameSession.Instance;
        session.ActiveCraft = _craft;

        foreach (Node c in _vesselRoot.GetChildren()) c.QueueFree();
        foreach (Node c in _markersRoot.GetChildren()) c.QueueFree();
        _visuals.Clear();

        var massProps = CompoundBodySolver.Compute(_craft);
        // Position rocket cleanly above hangar floor
        float liftY = -11.8f - (float)massProps.LowestPointLocalY;
        _vesselRoot.Position = new Vector3(0, liftY, 0);
        _markersRoot.Position = _vesselRoot.Position;

        foreach (var part in _craft.Parts)
        {
            var handles = PartMeshFactory.BuildPartVisual(part, includeFlightFx: false);
            if (string.Equals(part.InstanceId, _selectedPartId, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var mat in handles.BodyMaterials)
                {
                    mat.EmissionEnabled = true;
                    mat.Emission = new Color(0.25f, 0.55f, 0.95f);
                    mat.EmissionEnergyMultiplier = 0.55f;
                }
            }
            _vesselRoot.AddChild(handles.Root);
            _visuals[part.InstanceId] = handles;
        }

        // Overlay markers: Wet CoM (Yellow), Dry CoM (Red — RCS Build Aid!), CoT (Magenta), CoL (Cyan)
        AddMarkerSphere(massProps.CenterOfMassLocal.ToGodot(), 0.42f, new Color(1.0f, 0.85f, 0.12f));
        AddMarkerSphere(massProps.DryCenterOfMassLocal.ToGodot(), 0.30f, new Color(1.0f, 0.22f, 0.22f));
        AddMarkerSphere(massProps.CenterOfThrustLocal.ToGodot(), 0.34f, new Color(0.95f, 0.25f, 0.85f));
        AddMarkerSphere(massProps.CenterOfLiftLocal.ToGodot(), 0.32f, new Color(0.18f, 0.85f, 1.0f));
        _markersRoot.Visible = _showMarkers;

        // Center camera vertically on rocket mid-height
        _camHeight = liftY + (float)((massProps.LowestPointLocalY + massProps.HighestPointLocalY) * 0.5);
        UpdateCameraTransform();

        // Update Engineer Report & Delta-V UI
        var dv = DeltaVCalculator.Compute(_craft);
        double firstTwr = dv.Stages.FirstOrDefault(s => s.ActiveEngineCount > 0)?.TwrSeaLevel ?? 0.0;
        double heightM = massProps.HighestPointLocalY - massProps.LowestPointLocalY;
        double comShiftM = Vector3d.Distance(massProps.CenterOfMassLocal, massProps.DryCenterOfMassLocal);
        string stability = massProps.CenterOfLiftLocal.Y <= massProps.CenterOfMassLocal.Y
            ? $"Stable (CoL ≤ CoM • Dry Shift {comShiftM:F2}m)"
            : $"WARN: CoL > CoM • Dry Shift {comShiftM:F2}m";
        double effectiveCost = session.GetEffectiveCraftCost(_craft);
        string budget = session.Mode == GameMode.Career
            ? $"Cost: ${effectiveCost:N0} / Funds: ${session.Funds:N0}"
            : $"Cost: ${effectiveCost:N0} ({session.Mode})";

        _summaryLabel.Text =
            $"Parts: {_craft.PartCount}  |  Wet: {SimMathBridge.FormatMass(dv.WetMassKg)}  |  H: {heightM:F1}m\n" +
            $"{budget}  |  Science: {session.SpendableScience:F1}\n" +
            $"Total Δv: {dv.TotalDeltaVVacuum:F0} m/s (Vac) / {dv.TotalDeltaVSeaLevel:F0} m/s (SL)\n" +
            $"Liftoff TWR: {firstTwr:F2}   •   {stability}";

        // Career Facility Limit & Launch Readiness check
        bool canLaunch = session.ValidateCraftForLaunch(_craft, out string blockingReason);
        if (session.Mode == GameMode.Career)
        {
            int maxParts = session.Facilities.GetMaxPartCount(session.Mode);
            double maxMassT = session.Facilities.GetMaxLaunchMassKg(session.Mode) / 1000.0;
            string maxPartsText = maxParts == int.MaxValue ? "∞" : maxParts.ToString();
            string maxMassText = double.IsInfinity(maxMassT) ? "∞" : $"{maxMassT:F0}t";

            if (canLaunch)
            {
                _limitsLabel.Text = $"✓ PAD CLEAR: Parts {_craft.PartCount}/{maxPartsText} • Mass {dv.WetMassKg / 1000.0:F1}/{maxMassText}";
                _limitsLabel.AddThemeColorOverride("font_color", new Color(0.45f, 1.0f, 0.55f));
            }
            else
            {
                _limitsLabel.Text = $"✖ {blockingReason}";
                _limitsLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.48f, 0.42f));
            }
        }
        else
        {
            _limitsLabel.Text = $"✓ {session.Mode} Mode — Unrestricted Pad & VAB";
            _limitsLabel.AddThemeColorOverride("font_color", new Color(0.55f, 0.90f, 1.0f));
        }

        if (_launchBtn is not null)
        {
            _launchBtn.Disabled = !canLaunch;
            _launchBtn.Modulate = canLaunch ? new Color(0.45f, 1.0f, 0.55f) : new Color(0.85f, 0.45f, 0.45f);
        }

        // Active Contracts reminder so player knows mission targets while building
        var activeContracts = session.Contracts.ActiveContracts.Take(2).ToList();
        _contractsReminderLabel.Text = activeContracts.Count > 0
            ? "ACTIVE CONTRACTS:\n" + string.Join("\n", activeContracts.Select(c => $"• {c.Title}"))
            : "No active contracts — Accept one at Mission Control!";

        if (_selectedPartId is not null && _craft.TryGetPart(_selectedPartId, out var sel))
            _selectedPartLabel.Text = $"Selected: {sel.Definition.Name} (Stage {sel.StageIndex})";
        else
            _selectedPartLabel.Text = "Selected: None";

        // Populate Stages List
        foreach (Node c in _stageList.GetChildren()) c.QueueFree();
        foreach (var st in dv.Stages)
        {
            var lbl = new Label
            {
                Text = $"Stage {st.StageIndex}: Δv {st.DeltaVVacuum:F0} m/s (SL {st.DeltaVSeaLevel:F0}) | TWR {st.TwrSeaLevel:F2}/{st.TwrVacuum:F2} | {st.BurnTimeSeconds:F0}s",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 12);
            lbl.AddThemeColorOverride("font_color", st.DeltaVVacuum > 0 ? new Color(0.88f, 0.94f, 1.0f) : new Color(0.65f, 0.70f, 0.76f));
            _stageList.AddChild(lbl);
        }

        // Populate Clickable Part Tree
        foreach (Node c in _partTreeList.GetChildren()) c.QueueFree();
        foreach (var part in _craft.Parts.OrderByDescending(p => p.LocalPosition.Y))
        {
            string id = part.InstanceId;
            bool isSel = string.Equals(id, _selectedPartId, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Text = $"{(isSel ? "▶ " : "")}[S{part.StageIndex}] {part.Definition.Name} ({part.AttachmentMode})",
                Alignment = HorizontalAlignment.Left
            };
            btn.AddThemeFontSizeOverride("font_size", 12);
            btn.Pressed += () => { _selectedPartId = id; RebuildVesselVisualsAndStats(); };
            _partTreeList.AddChild(btn);
        }
    }

    private void AddMarkerSphere(Vector3 localPos, float radius, Color color)
    {
        var mat = new StandardMaterial3D
        {
            AlbedoColor = color,
            EmissionEnabled = true,
            Emission = color,
            EmissionEnergyMultiplier = 1.4f,
            NoDepthTest = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _markersRoot.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = radius, Height = radius * 2f },
            MaterialOverride = mat,
            Position = localPos
        });
    }

    private static PanelContainer CreatePanel(Vector2 pos, Vector2 size, Color bg)
    {
        var p = new PanelContainer { Position = pos, CustomMinimumSize = size, Size = size };
        var sb = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = new Color(0.24f, 0.42f, 0.68f, 0.5f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        p.AddThemeStyleboxOverride("panel", sb);
        return p;
    }

    private static Button AddBtn(Container parent, string text, Action onPressed)
    {
        var b = new Button { Text = text };
        b.AddThemeFontSizeOverride("font_size", 12);
        b.Pressed += onPressed;
        parent.AddChild(b);
        return b;
    }
}
