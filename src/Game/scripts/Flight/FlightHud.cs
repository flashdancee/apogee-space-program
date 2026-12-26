using Apogee.Game.Bridge;
using Apogee.SimCore.Career;
using Apogee.SimCore.Control;
using Apogee.SimCore.Orbital;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Flight;

public sealed record ExperimentHudStatus(
    string ExperimentId,
    string ShortTitle,
    bool CanKeep,
    bool CanTransmit,
    double KeepPoints,
    double TransmitPoints,
    string? DisabledHint);

/// <summary>
/// Full KSP-inspired Flight HUD: Altimeter (ASL/AGL), Speed (Surface/Orbit), Time Warp controls,
/// 3D NavBall (with target rendezvous markers), SAS &amp; RCS controls, Docking/Rendezvous telemetry,
/// EVA / Plant Flag / Board controls, Live Career Contracts &amp; Funds/Science/Rep,
/// KSP-authentic Keep vs. Transmit Science Experiments by Biome/Situation, QuickSave, Audio Mute, and Recovery modal.
/// </summary>
public partial class FlightHud : CanvasLayer
{
    public NavBall3D NavBall { get; private set; } = null!;
    public DockingAlignmentMfd DpaiMfd { get; private set; } = null!;
    public ScanSatMapWindow ScanSatWindow { get; private set; } = null!;

    // Callbacks wired by FlightController
    public event Action? OnToggleMap;
    public event Action? OnStagePressed;
    public event Action<SasMode>? OnSasModeSelected;
    public event Action<AutopilotMode>? OnAutopilotModeSelected;
    public event Action? OnToggleRcs;
    public event Action? OnUndockPressed;
    public event Action? OnToggleEva;
    public event Action? OnPlantFlag;
    public event Action? OnToggleMute;
    public event Action? OnToggleChatterer;
    public event Action<int>? OnWarpDelta;
    public event Action<string>? OnWarpToSpecial;
    public event Action<string, bool>? OnRunExperiment;
    public event Action? OnRunAllScience;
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
    private Label _guidanceLabel = null!;
    private Label _rendezvousLabel = null!;
    private Label _autopilotLabel = null!;
    private Label _careerStatusLabel = null!;
    private Label _contractsLabel = null!;
    private Label _scienceStatusLabel = null!;
    private Button _runAllSciBtn = null!;
    private VBoxContainer _scienceList = null!;
    private readonly Dictionary<string, (Label Title, Button KeepBtn, Button TxBtn)> _scienceRows = new();
    private Label _bannerLabel = null!;
    private ProgressBar _throttleBar = null!;
    private ProgressBar _thermalBar = null!;
    private ProgressBar _atmoBar = null!;
    private Button _rcsBtn = null!;
    private Button _undockBtn = null!;
    private Button _evaBtn = null!;
    private Button _flagBtn = null!;
    private Button _muteBtn = null!;
    private Button _chatterBtn = null!;
    private Button _recoverBtn = null!;
    private Button _mapBtn = null!;
    private PanelContainer _dpaiPanel = null!;
    private bool _dpaiManualToggle;
    private PanelContainer _recoveryModal = null!;
    private Label _recoveryBodyLabel = null!;
    private readonly Dictionary<SasMode, Button> _sasButtons = new();
    private readonly Dictionary<AutopilotMode, Button> _mjButtons = new();

    private double _bannerTimer;

    public override void _Ready()
    {
        BuildTopBar();
        BuildLeftStagingPanel();
        BuildRightTelemetryPanel();
        BuildBottomNavBallPanel();
        BuildFloatingMfdWidgets();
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
        _chatterBtn = SmallBtn("📻", () => OnToggleChatterer?.Invoke());
        warpRow.AddChild(_chatterBtn);
        warpRow.AddChild(SmallBtn("SCAN", () => ScanSatWindow.Visible = !ScanSatWindow.Visible));
        warpRow.AddChild(SmallBtn("DPAI", () => _dpaiManualToggle = !_dpaiManualToggle));
        warpBox.AddChild(warpRow);
        row.AddChild(warpBox);
    }

    private void BuildLeftStagingPanel()
    {
        var panel = CreateGlassPanel(new Vector2(12, 96), new Vector2(276, 650));
        AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 5);
        panel.AddChild(vbox);

        var hdr = new Label { Text = "STAGING, RCS, EVA & MECHJEB" };
        hdr.AddThemeFontSizeOverride("font_size", 13);
        vbox.AddChild(hdr);

        _stageLabel = new Label { Text = "Next Stage: --", AutowrapMode = TextServer.AutowrapMode.Word };
        _stageLabel.AddThemeFontSizeOverride("font_size", 12);
        _stageLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.85f, 0.40f));
        vbox.AddChild(_stageLabel);

        var stageBtn = SmallBtn("STAGE NEXT (SPACE)", () => OnStagePressed?.Invoke());
        stageBtn.CustomMinimumSize = new Vector2(0, 28);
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

        // Career-gated MechJeb Flight Computer controls
        var mjHdr = new Label { Text = "FLIGHT COMPUTER (MECHJEB)" };
        mjHdr.AddThemeFontSizeOverride("font_size", 11);
        mjHdr.AddThemeColorOverride("font_color", new Color(0.55f, 0.88f, 1.0f));
        vbox.AddChild(mjHdr);

        var mjRow = new HFlowContainer();
        mjRow.AddThemeConstantOverride("h_separation", 4);
        mjRow.AddThemeConstantOverride("v_separation", 4);
        (AutopilotMode Mode, string Label)[] mjModes =
        [
            (AutopilotMode.Off, "OFF"),
            (AutopilotMode.AscentGuidance, "Ascent 85k"),
            (AutopilotMode.ExecuteManeuverNode, "Exec Node"),
            (AutopilotMode.CircularizeAtAp, "Circ Ap"),
            (AutopilotMode.SuicideBurnLanding, "Auto-Land")
        ];
        foreach (var (m, text) in mjModes)
        {
            AutopilotMode captured = m;
            var btn = SmallBtn(text, () => OnAutopilotModeSelected?.Invoke(captured));
            _mjButtons[m] = btn;
            mjRow.AddChild(btn);
        }
        vbox.AddChild(mjRow);

        _autopilotLabel = new Label { Text = "Flight Computer: Standby", AutowrapMode = TextServer.AutowrapMode.Word };
        _autopilotLabel.AddThemeFontSizeOverride("font_size", 11);
        _autopilotLabel.AddThemeColorOverride("font_color", new Color(0.86f, 0.92f, 1.0f));
        vbox.AddChild(_autopilotLabel);

        vbox.AddChild(new HSeparator());

        _resourcesLabel = new Label { Text = "Propellant: --", AutowrapMode = TextServer.AutowrapMode.Word };
        _resourcesLabel.AddThemeFontSizeOverride("font_size", 11);
        vbox.AddChild(_resourcesLabel);

        vbox.AddChild(new Label { Text = "THERMAL LOAD" });
        _thermalBar = new ProgressBar { MinValue = 0, MaxValue = 100, Value = 10, CustomMinimumSize = new Vector2(0, 14) };
        vbox.AddChild(_thermalBar);

        vbox.AddChild(new HSeparator());

        _careerStatusLabel = new Label { Text = "CAREER", AutowrapMode = TextServer.AutowrapMode.Word };
        _careerStatusLabel.AddThemeFontSizeOverride("font_size", 11);
        _careerStatusLabel.AddThemeColorOverride("font_color", new Color(0.62f, 0.98f, 0.72f));
        vbox.AddChild(_careerStatusLabel);

        _contractsLabel = new Label { Text = "ACTIVE CONTRACTS:", AutowrapMode = TextServer.AutowrapMode.Word };
        _contractsLabel.AddThemeFontSizeOverride("font_size", 11);
        _contractsLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.90f, 1.0f));
        vbox.AddChild(_contractsLabel);
    }

    private void BuildRightTelemetryPanel()
    {
        var panel = CreateGlassPanel(new Vector2(1260, 96), new Vector2(328, 725));
        panel.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        panel.OffsetLeft = -340;
        panel.OffsetRight = -12;
        panel.OffsetTop = 96;
        panel.OffsetBottom = 821;
        AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 5);
        panel.AddChild(vbox);

        var hdr = new Label { Text = "ORBITAL, TRAJECTORIES & SCIENCE" };
        hdr.AddThemeFontSizeOverride("font_size", 13);
        vbox.AddChild(hdr);

        _orbitLabel = new Label { Text = "SoI: Aurelia", AutowrapMode = TextServer.AutowrapMode.Word };
        _orbitLabel.AddThemeFontSizeOverride("font_size", 12);
        _orbitLabel.AddThemeColorOverride("font_color", new Color(0.82f, 0.92f, 1.0f));
        vbox.AddChild(_orbitLabel);

        _maneuverLabel = new Label { Text = "No Maneuver Node", AutowrapMode = TextServer.AutowrapMode.Word };
        _maneuverLabel.AddThemeFontSizeOverride("font_size", 11);
        _maneuverLabel.AddThemeColorOverride("font_color", new Color(0.48f, 0.72f, 1.0f));
        vbox.AddChild(_maneuverLabel);

        _guidanceLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Word };
        _guidanceLabel.AddThemeFontSizeOverride("font_size", 11);
        _guidanceLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.78f, 0.36f));
        vbox.AddChild(_guidanceLabel);

        _rendezvousLabel = new Label { Text = "Target: Apogee Station Alpha", AutowrapMode = TextServer.AutowrapMode.Word };
        _rendezvousLabel.AddThemeFontSizeOverride("font_size", 11);
        _rendezvousLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.56f, 0.82f));
        vbox.AddChild(_rendezvousLabel);

        vbox.AddChild(new HSeparator());

        _mapBtn = SmallBtn("Toggle 3D Map View (M)", () => OnToggleMap?.Invoke());
        _mapBtn.CustomMinimumSize = new Vector2(0, 26);
        vbox.AddChild(_mapBtn);

        var sciHdrRow = new HBoxContainer();
        var sciHdr = new Label { Text = "[x] SCIENCE! (KEEP / TX)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        sciHdr.AddThemeFontSizeOverride("font_size", 11);
        sciHdr.AddThemeColorOverride("font_color", new Color(0.55f, 0.88f, 1.0f));
        sciHdrRow.AddChild(sciHdr);
        _runAllSciBtn = SmallBtn("🧪 Run All", () => OnRunAllScience?.Invoke());
        sciHdrRow.AddChild(_runAllSciBtn);
        vbox.AddChild(sciHdrRow);

        _scienceStatusLabel = new Label { Text = "Biome: LaunchPad • SurfaceLanded", AutowrapMode = TextServer.AutowrapMode.Word };
        _scienceStatusLabel.AddThemeFontSizeOverride("font_size", 11);
        _scienceStatusLabel.AddThemeColorOverride("font_color", new Color(0.82f, 0.92f, 0.98f));
        vbox.AddChild(_scienceStatusLabel);

        var sciScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 165) };
        _scienceList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _scienceList.AddThemeConstantOverride("separation", 4);
        sciScroll.AddChild(_scienceList);
        vbox.AddChild(sciScroll);

        vbox.AddChild(new HSeparator());

        var saveRow = new HBoxContainer();
        saveRow.AddChild(SmallBtn("QuickSave (F5)", () => OnQuickSave?.Invoke()));
        saveRow.AddChild(SmallBtn("QuickLoad (F9)", () => OnQuickLoad?.Invoke()));
        vbox.AddChild(saveRow);

        _recoverBtn = SmallBtn("RECOVER VESSEL ✓", () => OnRecoverVessel?.Invoke());
        _recoverBtn.Modulate = new Color(0.45f, 1.0f, 0.55f);
        _recoverBtn.Visible = false;
        vbox.AddChild(_recoverBtn);

        var navRow = new HBoxContainer();
        navRow.AddChild(SmallBtn("Revert to VAB", () => OnRevertToVab?.Invoke()));
        navRow.AddChild(SmallBtn("Space Center", () => Autoload.GameSession.Instance.GoToSpaceCenter()));
        vbox.AddChild(navRow);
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

    private void BuildFloatingMfdWidgets()
    {
        // Docking Port Alignment Indicator (DPAI) floating MFD
        _dpaiPanel = CreateGlassPanel(new Vector2(302, 580), new Vector2(204, 224));
        _dpaiPanel.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _dpaiPanel.OffsetLeft = 302;
        _dpaiPanel.OffsetRight = 506;
        _dpaiPanel.OffsetTop = -236;
        _dpaiPanel.OffsetBottom = -12;
        _dpaiPanel.Visible = false;
        AddChild(_dpaiPanel);

        var dv = new VBoxContainer();
        dv.AddThemeConstantOverride("separation", 4);
        _dpaiPanel.AddChild(dv);
        var dHdr = new Label { Text = "DOCKING ALIGNMENT (DPAI)", HorizontalAlignment = HorizontalAlignment.Center };
        dHdr.AddThemeFontSizeOverride("font_size", 11);
        dHdr.AddThemeColorOverride("font_color", new Color(0.45f, 1.0f, 0.65f));
        dv.AddChild(dHdr);
        DpaiMfd = new DockingAlignmentMfd();
        dv.AddChild(DpaiMfd);

        // SCANsat Orbital Cartography Map Window
        ScanSatWindow = new ScanSatMapWindow
        {
            Position = new Vector2(302, 100),
            Visible = false
        };
        AddChild(ScanSatWindow);
    }

    public void UpdateModGuidance(
        AutopilotMode autopilotMode,
        string autopilotStatus,
        BurnGuidanceTelemetry burnGuidance,
        LandingPrediction? landingPrediction,
        bool chattererEnabled,
        RendezvousTelemetry? rendezvous,
        SimCore.Math.Quaterniond vesselOrientation,
        int activeAlarmCount)
    {
        _chatterBtn.Modulate = chattererEnabled ? new Color(0.55f, 0.96f, 0.68f) : new Color(0.55f, 0.55f, 0.55f);
        _autopilotLabel.Text = autopilotStatus + (activeAlarmCount > 0 ? $" | ⏰ {activeAlarmCount} Alarm(s)" : "");

        foreach (var (m, btn) in _mjButtons)
            btn.Modulate = m == autopilotMode ? new Color(0.45f, 0.96f, 1.0f) : Colors.White;

        var lines = new List<string>();
        if (burnGuidance.HasManeuverGuidance)
            lines.Add($"BURN START: T-{SimMathBridge.FormatDuration(System.Math.Max(0.0, burnGuidance.StartBurnInSeconds))} (Dur {burnGuidance.ManeuverBurnDurationSeconds:F0}s)");
        if (burnGuidance.HasSuicideBurnGuidance)
            lines.Add($"SUICIDE BURN: T-{burnGuidance.SuicideBurnStartInSeconds:F1}s | Impact {burnGuidance.TimeToImpactSeconds:F1}s ({burnGuidance.SuicideBurnDeltaV:F0} m/s)");
        if (landingPrediction is { WillImpact: true } lp)
            lines.Add($"TRAJECTORIES: Impact {SimMathBridge.FormatDistance(lp.DistanceFromSpaceCenterMeters)} from KSC (~{lp.EstimatedRecoveryRefundFraction * 100.0:F0}% refund, {lp.PeakDecelerationG:F1}G)");

        _guidanceLabel.Text = string.Join("\n", lines);
        _guidanceLabel.Visible = lines.Count > 0;

        bool autoShowDpai = rendezvous is { HasTarget: true, DistanceMeters: < 2500.0 };
        _dpaiPanel.Visible = autoShowDpai || _dpaiManualToggle;
        if (_dpaiPanel.Visible)
            DpaiMfd.UpdateAlignment(rendezvous, vesselOrientation);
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

        _recoveryModal = CreateGlassPanel(new Vector2(500, 200), new Vector2(620, 460));
        _recoveryModal.SetAnchorsPreset(Control.LayoutPreset.Center);
        _recoveryModal.OffsetLeft = -310;
        _recoveryModal.OffsetRight = 310;
        _recoveryModal.OffsetTop = -230;
        _recoveryModal.OffsetBottom = 230;
        _recoveryModal.Visible = false;
        AddChild(_recoveryModal);

        var rv = new VBoxContainer();
        rv.AddThemeConstantOverride("separation", 10);
        _recoveryModal.AddChild(rv);

        var rTitle = new Label { Text = "MISSION RECOVERY SUMMARY", HorizontalAlignment = HorizontalAlignment.Center };
        rTitle.AddThemeFontSizeOverride("font_size", 22);
        rTitle.AddThemeColorOverride("font_color", new Color(0.55f, 0.96f, 0.72f));
        rv.AddChild(rTitle);
        rv.AddChild(new HSeparator());

        var rScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _recoveryBodyLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Word, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _recoveryBodyLabel.AddThemeFontSizeOverride("font_size", 13);
        rScroll.AddChild(_recoveryBodyLabel);
        rv.AddChild(rScroll);

        var rRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        rRow.AddThemeConstantOverride("separation", 10);
        var kscBtn = SmallBtn("Space Center Hub", () => Autoload.GameSession.Instance.GoToSpaceCenter());
        kscBtn.Modulate = new Color(0.45f, 1.0f, 0.55f);
        rRow.AddChild(kscBtn);
        rRow.AddChild(SmallBtn("R&D Tech Tree", () => Autoload.GameSession.Instance.GoToMissionControl(1)));
        rRow.AddChild(SmallBtn("Mission Control", () => Autoload.GameSession.Instance.GoToMissionControl(0)));
        rRow.AddChild(SmallBtn("VAB", () => OnRevertToVab?.Invoke()));
        rv.AddChild(rRow);
    }

    public void UpdateSciencePanel(
        string bodyName,
        string biome,
        FlightSituation situation,
        int storedCount,
        double storedPoints,
        bool hasAntenna,
        IReadOnlyList<ExperimentHudStatus> experiments)
    {
        string antTxt = hasAntenna ? "Antenna OK" : "No Antenna";
        int readyCount = experiments.Count(e => e.CanKeep);
        double readyPts = experiments.Where(e => e.CanKeep).Sum(e => e.KeepPoints);
        _runAllSciBtn.Disabled = readyCount == 0;
        _runAllSciBtn.Text = readyCount > 0 ? $"🧪 Run All ({readyCount}: +{readyPts:F1})" : "All Done";
        _runAllSciBtn.Modulate = readyCount > 0 ? new Color(0.48f, 1.0f, 0.58f) : Colors.White;

        _scienceStatusLabel.Text =
            $"{bodyName} • {biome} ({situation})\n" +
            $"On-Board: {storedCount} (+{storedPoints:F1} Sci) • {antTxt}";

        foreach (var exp in experiments)
        {
            if (!_scienceRows.TryGetValue(exp.ExperimentId, out var row))
            {
                var hbox = new HBoxContainer();
                hbox.AddThemeConstantOverride("separation", 4);

                var lbl = new Label
                {
                    Text = exp.ShortTitle,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    ClipText = true
                };
                lbl.AddThemeFontSizeOverride("font_size", 11);

                string capturedId = exp.ExperimentId;
                var keepBtn = SmallBtn("Keep", () => OnRunExperiment?.Invoke(capturedId, false));
                keepBtn.CustomMinimumSize = new Vector2(68, 22);
                var txBtn = SmallBtn("Tx", () => OnRunExperiment?.Invoke(capturedId, true));
                txBtn.CustomMinimumSize = new Vector2(62, 22);

                hbox.AddChild(lbl);
                hbox.AddChild(keepBtn);
                hbox.AddChild(txBtn);
                _scienceList.AddChild(hbox);

                row = (lbl, keepBtn, txBtn);
                _scienceRows[exp.ExperimentId] = row;
            }

            row.Title.Text = exp.DisabledHint is not null ? $"{exp.ShortTitle} ({exp.DisabledHint})" : exp.ShortTitle;
            row.Title.AddThemeColorOverride("font_color",
                exp.CanKeep || exp.CanTransmit
                    ? new Color(0.88f, 0.96f, 1.0f)
                    : new Color(0.55f, 0.60f, 0.68f));

            row.KeepBtn.Disabled = !exp.CanKeep;
            row.KeepBtn.Text = exp.CanKeep ? $"Keep +{exp.KeepPoints:F1}" : "Keep --";
            row.KeepBtn.Modulate = exp.CanKeep ? new Color(0.52f, 1.0f, 0.62f) : Colors.White;

            row.TxBtn.Disabled = !exp.CanTransmit;
            row.TxBtn.Text = exp.CanTransmit ? $"Tx +{exp.TransmitPoints:F1}" : "Tx --";
            row.TxBtn.Modulate = exp.CanTransmit ? new Color(0.50f, 0.85f, 1.0f) : Colors.White;
        }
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
        GameMode gameMode,
        double funds,
        double spendableScience,
        double reputation,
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

        _careerStatusLabel.Text = gameMode == GameMode.Career
            ? $"FUNDS: ${funds:N0} | SCI: {spendableScience:F1} | REP: {reputation / 10.0:F0}%"
            : $"{gameMode.ToString().ToUpper()} | SCI: {spendableScience:F1}";

        var contractLines = activeContracts.Take(3).Select(c => $"• {c.Title}").ToList();
        _contractsLabel.Text = contractLines.Count > 0
            ? "ACTIVE CONTRACTS:\n" + string.Join("\n", contractLines)
            : "No Active Contracts (Accept in Mission Control)";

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
            ? "  (No new experiment reports on this flight)"
            : string.Join("\n", summary.ScienceReports.Select(r =>
                $"  • {r.Title} ({r.BodyName} - {r.Biome} - {r.Situation}) [{(r.WasTransmitted ? "Transmitted" : "Recovered")}]: +{r.SciencePoints:F1} Sci"));

        string flightBonusLine = summary.VesselFlightRecoveryScience > 0.0
            ? $"  ★ Vessel Flight Recovery Bonus: +{summary.VesselFlightRecoveryScience:F1} Sci\n"
            : "";

        string refundLine = summary.VesselFundsRefunded > 0.0
            ? $"Parts Refunded: +${summary.VesselFundsRefunded:N0} ({summary.RecoveryRefundFraction * 100.0:F0}% distance recovery)\n"
            : "";

        _recoveryBodyLabel.Text =
            $"Spacecraft: {summary.VesselName}\n" +
            $"Status: {(summary.LandedSafely ? "SAFE RECOVERY ON AURELIA" : "MISSION ENDED")}\n" +
            $"Mission Duration: {SimMathBridge.FormatDuration(summary.MissionElapsedSeconds)}   |   Peak Altitude: {SimMathBridge.FormatDistance(summary.MaxAltitudeMeters)}\n" +
            $"Bodies Visited: {string.Join(", ", summary.BodiesVisited)}\n\n" +
            refundLine +
            $"Reputation Gained: +{summary.ReputationGained:F1}\n" +
            $"Total Science Earned This Flight: +{summary.TotalScienceEarned:F1} pts\n" +
            flightBonusLine +
            reportsText;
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
