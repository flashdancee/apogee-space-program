using Apogee.Game.Bridge;
using Apogee.SimCore.Career;
using Apogee.SimCore.Control;
using Apogee.SimCore.Orbital;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Full KSP-inspired Flight HUD: Altimeter (ASL/AGL), Speed (Surface/Orbit), Time Warp controls,
/// 3D NavBall (with target rendezvous markers), SAS &amp; RCS controls, Docking/Rendezvous telemetry,
/// EVA / Plant Flag / Board controls, Live Career Contracts, Science, QuickSave, Audio Mute, and Recovery modal.
/// </summary>
public partial class FlightHud : CanvasLayer
{
    public NavBall3D NavBall { get; private set; } = null!;

    // Callbacks wired by FlightController
    public event Action? OnToggleMap;
    public event Action? OnStagePressed;
    public event Action<SasMode>? OnSasModeSelected;
    public event Action? OnToggleRcs;
    public event Action? OnUndockPressed;
    public event Action? OnToggleEva;
    public event Action? OnPlantFlag;
    public event Action? OnToggleMute;
    public event Action<int>? OnWarpDelta;
    public event Action<string>? OnWarpToSpecial;
    public event Action<string>? OnCollectScience;
    public event Action? OnQuickSave;
    public event Action? OnQuickLoad;
    public event Action? OnRecoverVessel;
    public event Action? OnRevertToVab;
    public event Action? OnToggleLegs;
    public event Action? OnToggleVelocityMode;
    public event Action? OnToggleAltitudeMode;

    // Telemetry labels & bars
    private Label _altLabel = null!;
    private Label _vSpeedLabel = null!;
    private Label _speedLabel = null!;
    private Label _metWarpLabel = null!;
    private Label _orbitLabel = null!;
    private Label _stageLabel = null!;
    private Label _resourcesLabel = null!;
    private Label _maneuverLabel = null!;
    private Label _rendezvousLabel = null!;
    private Label _contractsLabel = null!;
    private Label _bannerLabel = null!;
    private ProgressBar _throttleBar = null!;
    private ProgressBar _thermalBar = null!;
    private ProgressBar _atmoBar = null!;
    private Button _rcsBtn = null!;
    private Button _undockBtn = null!;
    private Button _evaBtn = null!;
    private Button _flagBtn = null!;
    private Button _muteBtn = null!;
    private Button _recoverBtn = null!;
    private Button _mapBtn = null!;
    private PanelContainer _recoveryModal = null!;
    private Label _recoveryBodyLabel = null!;
    private readonly Dictionary<SasMode, Button> _sasButtons = new();

    private double _bannerTimer;

    public override void _Ready()
    {
        BuildTopBar();
        BuildLeftStagingPanel();
        BuildRightTelemetryPanel();
        BuildBottomNavBallPanel();
        BuildBannerAndRecoveryModal();
    }

    public override void _Process(double delta)
    {
        if (_bannerTimer > 0.0)
        {
            _bannerTimer -= delta;
            if (_bannerTimer <= 0.0)
                _bannerLabel.Visible = false;
        }
    }

    public void ShowBanner(string message, double seconds = 3.5)
    {
        _bannerLabel.Text = message;
        _bannerLabel.Visible = true;
        _bannerTimer = seconds;
    }

    private void BuildTopBar()
    {
        var panel = CreateGlassPanel(new Vector2(410, 8), new Vector2(820, 74));
        panel.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        panel.OffsetLeft = -410;
        panel.OffsetRight = 410;
        panel.OffsetTop = 8;
        panel.OffsetBottom = 84;
        AddChild(panel);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        panel.AddChild(row);

        // Speed & Mode button
        var spdBox = new VBoxContainer();
        _speedLabel = new Label { Text = "SRF 0.0 m/s" };
        _speedLabel.AddThemeFontSizeOverride("font_size", 16);
        _speedLabel.AddThemeColorOverride("font_color", new Color(0.55f, 0.96f, 0.65f));
        spdBox.AddChild(_speedLabel);
        spdBox.AddChild(SmallBtn("Mode: SRF/ORB", () => OnToggleVelocityMode?.Invoke()));
        row.AddChild(spdBox);

        // Altimeter & VSI
        var altBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _altLabel = new Label { Text = "ALT 0 m (AGL)", HorizontalAlignment = HorizontalAlignment.Center };
        _altLabel.AddThemeFontSizeOverride("font_size", 20);
        altBox.AddChild(_altLabel);

        var altRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _vSpeedLabel = new Label { Text = "VSI +0.0 m/s" };
        _vSpeedLabel.AddThemeFontSizeOverride("font_size", 12);
        altRow.AddChild(_vSpeedLabel);
        altRow.AddChild(SmallBtn("ASL/AGL", () => OnToggleAltitudeMode?.Invoke()));
        altBox.AddChild(altRow);
        row.AddChild(altBox);

        // Atmosphere density gauge
        var atmoBox = new VBoxContainer { CustomMinimumSize = new Vector2(96, 0) };
        atmoBox.AddChild(new Label { Text = "ATMO", HorizontalAlignment = HorizontalAlignment.Center });
        _atmoBar = new ProgressBar { MinValue = 0, MaxValue = 100, Value = 100, ShowPercentage = false, CustomMinimumSize = new Vector2(92, 14) };
        atmoBox.AddChild(_atmoBar);
        row.AddChild(atmoBox);

        // MET & Time Warp Controls
        var warpBox = new VBoxContainer();
        _metWarpLabel = new Label { Text = "T+ 00:00  |  1x" };
        _metWarpLabel.AddThemeFontSizeOverride("font_size", 13);
        warpBox.AddChild(_metWarpLabel);

        var warpRow = new HBoxContainer();
        warpRow.AddChild(SmallBtn("◄", () => OnWarpDelta?.Invoke(-1)));
        warpRow.AddChild(SmallBtn("►", () => OnWarpDelta?.Invoke(+1)));
        warpRow.AddChild(SmallBtn("→Ap", () => OnWarpToSpecial?.Invoke("Ap")));
        warpRow.AddChild(SmallBtn("→Pe", () => OnWarpToSpecial?.Invoke("Pe")));
        warpRow.AddChild(SmallBtn("→Node", () => OnWarpToSpecial?.Invoke("Node")));
        _muteBtn = SmallBtn("🔊", () => OnToggleMute?.Invoke());
        warpRow.AddChild(_muteBtn);
        warpBox.AddChild(warpRow);
        row.AddChild(warpBox);
    }

    private void BuildLeftStagingPanel()
    {
        var panel = CreateGlassPanel(new Vector2(12, 96), new Vector2(262, 520));
        AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 6);
        panel.AddChild(vbox);

        var hdr = new Label { Text = "STAGING, RCS & EVA" };
        hdr.AddThemeFontSizeOverride("font_size", 14);
        vbox.AddChild(hdr);

        _stageLabel = new Label { Text = "Next Stage: --", AutowrapMode = TextServer.AutowrapMode.Word };
        _stageLabel.AddThemeFontSizeOverride("font_size", 12);
        _stageLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.85f, 0.40f));
        vbox.AddChild(_stageLabel);

        var stageBtn = SmallBtn("STAGE NEXT (SPACE)", () => OnStagePressed?.Invoke());
        stageBtn.CustomMinimumSize = new Vector2(0, 30);
        vbox.AddChild(stageBtn);

        var actRow = new HBoxContainer();
        _rcsBtn = SmallBtn("RCS: OFF (R)", () => OnToggleRcs?.Invoke());
        actRow.AddChild(_rcsBtn);
        actRow.AddChild(SmallBtn("Gear/Legs (G)", () => OnToggleLegs?.Invoke()));
        vbox.AddChild(actRow);

        var evaRow = new HBoxContainer();
        _evaBtn = SmallBtn("Go EVA (V)", () => OnToggleEva?.Invoke());
        _flagBtn = SmallBtn("Plant Flag (F)", () => OnPlantFlag?.Invoke());
        _flagBtn.Visible = false;
        evaRow.AddChild(_evaBtn);
        evaRow.AddChild(_flagBtn);
        vbox.AddChild(evaRow);

        _undockBtn = SmallBtn("UNDOCK PORTS (U)", () => OnUndockPressed?.Invoke());
        _undockBtn.Modulate = new Color(1.0f, 0.65f, 0.35f);
        _undockBtn.Visible = false;
        vbox.AddChild(_undockBtn);

        vbox.AddChild(new HSeparator());

        _resourcesLabel = new Label { Text = "Propellant: --", AutowrapMode = TextServer.AutowrapMode.Word };
        _resourcesLabel.AddThemeFontSizeOverride("font_size", 11);
        vbox.AddChild(_resourcesLabel);

        vbox.AddChild(new Label { Text = "THERMAL LOAD" });
        _thermalBar = new ProgressBar { MinValue = 0, MaxValue = 100, Value = 10, CustomMinimumSize = new Vector2(0, 14) };
        vbox.AddChild(_thermalBar);

        vbox.AddChild(new HSeparator());

        _contractsLabel = new Label { Text = "ACTIVE CONTRACTS:", AutowrapMode = TextServer.AutowrapMode.Word };
        _contractsLabel.AddThemeFontSizeOverride("font_size", 11);
        _contractsLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.90f, 1.0f));
        vbox.AddChild(_contractsLabel);
    }

    private void BuildRightTelemetryPanel()
    {
        var panel = CreateGlassPanel(new Vector2(1290, 96), new Vector2(298, 560));
        panel.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        panel.OffsetLeft = -310;
        panel.OffsetRight = -12;
        panel.OffsetTop = 96;
        panel.OffsetBottom = 656;
        AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 6);
        panel.AddChild(vbox);

        var hdr = new Label { Text = "ORBITAL & RENDEZVOUS" };
        hdr.AddThemeFontSizeOverride("font_size", 14);
        vbox.AddChild(hdr);

        _orbitLabel = new Label { Text = "SoI: Aurelia", AutowrapMode = TextServer.AutowrapMode.Word };
        _orbitLabel.AddThemeFontSizeOverride("font_size", 12);
        _orbitLabel.AddThemeColorOverride("font_color", new Color(0.82f, 0.92f, 1.0f));
        vbox.AddChild(_orbitLabel);

        _maneuverLabel = new Label { Text = "No Maneuver Node", AutowrapMode = TextServer.AutowrapMode.Word };
        _maneuverLabel.AddThemeFontSizeOverride("font_size", 11);
        _maneuverLabel.AddThemeColorOverride("font_color", new Color(0.48f, 0.72f, 1.0f));
        vbox.AddChild(_maneuverLabel);

        _rendezvousLabel = new Label { Text = "Target: Apogee Station Alpha", AutowrapMode = TextServer.AutowrapMode.Word };
        _rendezvousLabel.AddThemeFontSizeOverride("font_size", 11);
        _rendezvousLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.56f, 0.82f));
        vbox.AddChild(_rendezvousLabel);

        vbox.AddChild(new HSeparator());

        _mapBtn = SmallBtn("Toggle 3D Map View (M)", () => OnToggleMap?.Invoke());
        _mapBtn.CustomMinimumSize = new Vector2(0, 30);
        vbox.AddChild(_mapBtn);

        vbox.AddChild(new Label { Text = "SCIENCE EXPERIMENTS" });
        vbox.AddChild(SmallBtn("Crew Flight Report", () => OnCollectScience?.Invoke("crew_report")));
        vbox.AddChild(SmallBtn("Gravimetric Telemetry Scan", () => OnCollectScience?.Invoke("telemetry_scan")));
        vbox.AddChild(SmallBtn("Surface Regolith Sample", () => OnCollectScience?.Invoke("surface_sample")));

        vbox.AddChild(new HSeparator());

        var saveRow = new HBoxContainer();
        saveRow.AddChild(SmallBtn("QuickSave (F5)", () => OnQuickSave?.Invoke()));
        saveRow.AddChild(SmallBtn("QuickLoad (F9)", () => OnQuickLoad?.Invoke()));
        vbox.AddChild(saveRow);

        _recoverBtn = SmallBtn("RECOVER VESSEL ✓", () => OnRecoverVessel?.Invoke());
        _recoverBtn.Modulate = new Color(0.45f, 1.0f, 0.55f);
        _recoverBtn.Visible = false;
        vbox.AddChild(_recoverBtn);

        vbox.AddChild(SmallBtn("Revert to VAB / SPH", () => OnRevertToVab?.Invoke()));
    }

    private void BuildBottomNavBallPanel()
    {
        var panel = CreateGlassPanel(new Vector2(560, 666), new Vector2(480, 228));
        panel.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
        panel.OffsetLeft = -240;
        panel.OffsetRight = 240;
        panel.OffsetTop = -234;
        panel.OffsetBottom = -6;
        AddChild(panel);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        panel.AddChild(row);

        var thrBox = new VBoxContainer { CustomMinimumSize = new Vector2(52, 0) };
        thrBox.AddChild(new Label { Text = "THR", HorizontalAlignment = HorizontalAlignment.Center });
        _throttleBar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            FillMode = (int)ProgressBar.FillModeEnum.BottomToTop,
            CustomMinimumSize = new Vector2(36, 175),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter
        };
        thrBox.AddChild(_throttleBar);
        row.AddChild(thrBox);

        NavBall = new NavBall3D();
        row.AddChild(NavBall);

        var sasBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        sasBox.AddChild(new Label { Text = "SAS AUTOPILOT (T)" });

        var sasGrid = new GridContainer { Columns = 2 };
        sasGrid.AddThemeConstantOverride("h_separation", 4);
        sasGrid.AddThemeConstantOverride("v_separation", 4);
        sasBox.AddChild(sasGrid);

        (SasMode Mode, string Label)[] modes =
        [
            (SasMode.Off, "OFF"),
            (SasMode.StabilityAssist, "STAB"),
            (SasMode.Prograde, "PRO ◎"),
            (SasMode.Retrograde, "RET ⊗"),
            (SasMode.Normal, "NRM △"),
            (SasMode.AntiNormal, "ANM ▽"),
            (SasMode.RadialOut, "RAD+ ◇"),
            (SasMode.RadialIn, "RAD- ◆"),
            (SasMode.Maneuver, "MAN ✦")
        ];
        foreach (var (m, text) in modes)
        {
            SasMode captured = m;
            var btn = SmallBtn(text, () => OnSasModeSelected?.Invoke(captured));
            _sasButtons[m] = btn;
            sasGrid.AddChild(btn);
        }

        row.AddChild(sasBox);
    }

    private void BuildBannerAndRecoveryModal()
    {
        _bannerLabel = new Label
        {
            Text = "",
            HorizontalAlignment = HorizontalAlignment.Center,
            Visible = false
        };
        _bannerLabel.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        _bannerLabel.OffsetLeft = -380;
        _bannerLabel.OffsetRight = 380;
        _bannerLabel.OffsetTop = 100;
        _bannerLabel.OffsetBottom = 138;
        _bannerLabel.AddThemeFontSizeOverride("font_size", 18);
        _bannerLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.90f, 0.45f));
        AddChild(_bannerLabel);

        _recoveryModal = CreateGlassPanel(new Vector2(520, 220), new Vector2(560, 390));
        _recoveryModal.SetAnchorsPreset(Control.LayoutPreset.Center);
        _recoveryModal.OffsetLeft = -280;
        _recoveryModal.OffsetRight = 280;
        _recoveryModal.OffsetTop = -195;
        _recoveryModal.OffsetBottom = 195;
        _recoveryModal.Visible = false;
        AddChild(_recoveryModal);

        var rv = new VBoxContainer();
        rv.AddThemeConstantOverride("separation", 10);
        _recoveryModal.AddChild(rv);

        var rTitle = new Label { Text = "MISSION RECOVERY SUMMARY", HorizontalAlignment = HorizontalAlignment.Center };
        rTitle.AddThemeFontSizeOverride("font_size", 22);
        rv.AddChild(rTitle);
        rv.AddChild(new HSeparator());

        _recoveryBodyLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Word, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _recoveryBodyLabel.AddThemeFontSizeOverride("font_size", 14);
        rv.AddChild(_recoveryBodyLabel);

        var rRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        rRow.AddThemeConstantOverride("separation", 14);
        rRow.AddChild(SmallBtn("Mission Control / R&D", () => Autoload.GameSession.Instance.GoToMissionControl()));
        rRow.AddChild(SmallBtn("Return to VAB", () => OnRevertToVab?.Invoke()));
        rRow.AddChild(SmallBtn("Main Menu", () => Autoload.GameSession.Instance.GoToMainMenu()));
        rv.AddChild(rRow);
    }

    public void UpdateTelemetry(
        string bodyName,
        double altitudeDisplay,
        bool showAgl,
        double verticalSpeed,
        double speedDisplay,
        bool orbitalSpeedMode,
        double metSeconds,
        double warpFactor,
        bool onRails,
        double pressureAtm,
        double throttle,
        double gLoad,
        double maxThermalFrac,
        double dynamicPressurePa,
        KeplerElements orbit,
        double bodyRadius,
        int nextStage,
        VesselGraph vessel,
        SasMode sasMode,
        bool rcsEnabled,
        bool isOnEva,
        double evaPropellant,
        bool audioMuted,
        RendezvousTelemetry? rendezvous,
        IEnumerable<ContractDefinition> activeContracts,
        ManeuverNode? activeManeuver,
        double currentUt,
        double burnDuration,
        bool canRecover,
        bool mapModeActive)
    {
        _altLabel.Text = $"{SimMathBridge.FormatDistance(altitudeDisplay)}  ({(showAgl ? "AGL" : "ASL")})";
        _vSpeedLabel.Text = $"VSI {verticalSpeed:+0.0;-0.0;+0.0} m/s  |  {gLoad:F1}G";
        _speedLabel.Text = $"{(orbitalSpeedMode ? "ORB" : "SRF")} {SimMathBridge.FormatSpeed(speedDisplay)}";
        _metWarpLabel.Text = $"T+ {SimMathBridge.FormatDuration(metSeconds)}  |  {warpFactor:G}x{(onRails ? " RAILS" : "")}";

        _atmoBar.Value = System.Math.Clamp(pressureAtm * 100.0, 0.0, 100.0);
        _throttleBar.Value = System.Math.Clamp(throttle * 100.0, 0.0, 100.0);
        _thermalBar.Value = System.Math.Clamp(maxThermalFrac * 100.0, 0.0, 100.0);

        double apAlt = orbit.ApoapsisAltitude(bodyRadius);
        double peAlt = orbit.PeriapsisAltitude(bodyRadius);
        _orbitLabel.Text =
            $"SoI: {bodyName}\n" +
            $"Apoapsis: {SimMathBridge.FormatDistance(apAlt)}\n" +
            $"Periapsis: {SimMathBridge.FormatDistance(peAlt)}\n" +
            $"Ecc: {orbit.Eccentricity:F3}  |  Inc: {orbit.Inclination * SimCore.Math.AstroConstants.RadToDeg:F1}°\n" +
            $"Period: {SimMathBridge.FormatDuration(orbit.OrbitalPeriod)}  |  Q: {dynamicPressurePa / 1000.0:F1} kPa";

        _stageLabel.Text = isOnEva
            ? $"EVA ACTIVE • Jetpack Fuel: {evaPropellant:F2} / 5.0"
            : nextStage >= 0
                ? $"Next Stage: {nextStage}  (Parts: {vessel.PartCount})"
                : $"All Stages Fired  (Parts: {vessel.PartCount})";

        _rcsBtn.Text = rcsEnabled ? "RCS: ON (R)" : "RCS: OFF (R)";
        _rcsBtn.Modulate = rcsEnabled ? new Color(0.45f, 0.95f, 1.0f) : Colors.White;
        _evaBtn.Text = isOnEva ? "Board Vessel (B)" : "Go EVA (V)";
        _flagBtn.Visible = isOnEva;
        _undockBtn.Visible = vessel.HasDockedConnection;
        _muteBtn.Text = audioMuted ? "🔇" : "🔊";

        double lf = vessel.Parts.Sum(p => p.GetResource("LiquidFuel"));
        double lfMax = vessel.Parts.Sum(p => p.GetMaxResource("LiquidFuel"));
        double ox = vessel.Parts.Sum(p => p.GetResource("Oxidizer"));
        double oxMax = vessel.Parts.Sum(p => p.GetMaxResource("Oxidizer"));
        double mono = vessel.Parts.Sum(p => p.GetResource("MonoPropellant"));
        double monoMax = vessel.Parts.Sum(p => p.GetMaxResource("MonoPropellant"));
        double sf = vessel.Parts.Sum(p => p.GetResource("SolidFuel"));
        double sfMax = vessel.Parts.Sum(p => p.GetMaxResource("SolidFuel"));
        double ec = vessel.Parts.Sum(p => p.GetResource("ElectricCharge"));
        double ecMax = vessel.Parts.Sum(p => p.GetMaxResource("ElectricCharge"));
        double abl = vessel.Parts.Sum(p => p.GetResource("Ablator"));
        double ablMax = vessel.Parts.Sum(p => p.GetMaxResource("Ablator"));

        _resourcesLabel.Text =
            $"LiquidFuel: {lf:F0}/{lfMax:F0} kg  |  Ox: {ox:F0}/{oxMax:F0}\n" +
            (monoMax > 0 ? $"MonoProp:   {mono:F0}/{monoMax:F0} kg (IJKL/HN)\n" : "") +
            (sfMax > 0 ? $"SolidFuel:  {sf:F0}/{sfMax:F0} kg\n" : "") +
            $"Power: {ec:F0}/{ecMax:F0} EC" +
            (ablMax > 0 ? $"  |  Ablator: {abl:F0}/{ablMax:F0}" : "");

        var contractLines = activeContracts.Take(3).Select(c => $"• {c.Title}").ToList();
        _contractsLabel.Text = contractLines.Count > 0
            ? "CONTRACTS:\n" + string.Join("\n", contractLines)
            : "All Active Contracts Completed!";

        if (activeManeuver is not null)
        {
            double tMinus = activeManeuver.BurnUt - currentUt;
            _maneuverLabel.Text = $"MANEUVER: Δv {activeManeuver.TotalDeltaV:F1} m/s | T-{SimMathBridge.FormatDuration(tMinus)} (~{burnDuration:F0}s)";
        }
        else
        {
            _maneuverLabel.Text = "No Maneuver Node (Press M for Map)";
        }

        if (vessel.HasDockedConnection)
        {
            _rendezvousLabel.Text = "★ DOCKED WITH APOGEE STATION ALPHA! (Press U to Undock)";
        }
        else if (rendezvous is { HasTarget: true } r)
        {
            string mag = r.WithinMagneticCapture ? " [MAGNET LOCK]" : "";
            _rendezvousLabel.Text =
                $"Target: {r.TargetName}{mag}\n" +
                $"Dist: {SimMathBridge.FormatDistance(r.DistanceMeters)} | RelV: {r.RelativeVelocityWorld.Length:F1} m/s | Align: {r.PortAlignmentAngleDeg:F0}°";
        }
        else
        {
            _rendezvousLabel.Text = "Target Station: Orbiting Aurelia (100 km)";
        }

        foreach (var (m, btn) in _sasButtons)
            btn.Modulate = m == sasMode ? new Color(0.45f, 1.0f, 0.55f) : Colors.White;

        _recoverBtn.Visible = canRecover;
        _mapBtn.Text = mapModeActive ? "Return to Flight View (M)" : "Open 3D Map View (M)";
    }

    public void ShowRecoverySummary(MissionRecoverySummary summary)
    {
        string reportsText = summary.ScienceReports.Count == 0
            ? "  (No new experiments recorded)"
            : string.Join("\n", summary.ScienceReports.Select(r => $"  • {r.Title} ({r.BodyName} - {r.Situation}): +{r.SciencePoints:F1} Sci"));

        _recoveryBodyLabel.Text =
            $"Spacecraft: {summary.VesselName}\n" +
            $"Mission Duration: {SimMathBridge.FormatDuration(summary.MissionElapsedSeconds)}\n" +
            $"Peak Altitude: {SimMathBridge.FormatDistance(summary.MaxAltitudeMeters)}\n" +
            $"Bodies Visited: {string.Join(", ", summary.BodiesVisited)}\n" +
            $"Status: {(summary.LandedSafely ? "SAFE RECOVERY" : "MISSION ENDED")}\n\n" +
            $"Science Earned: +{summary.TotalScienceEarned:F1} pts\n{reportsText}";
        _recoveryModal.Visible = true;
    }

    private static PanelContainer CreateGlassPanel(Vector2 pos, Vector2 size)
    {
        var p = new PanelContainer { Position = pos, CustomMinimumSize = size, Size = size };
        var sb = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.06f, 0.11f, 0.84f),
            BorderColor = new Color(0.24f, 0.45f, 0.72f, 0.55f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        p.AddThemeStyleboxOverride("panel", sb);
        return p;
    }

    private static Button SmallBtn(string text, Action onClick)
    {
        var b = new Button { Text = text };
        b.AddThemeFontSizeOverride("font_size", 11);
        b.Pressed += onClick;
        return b;
    }
}
