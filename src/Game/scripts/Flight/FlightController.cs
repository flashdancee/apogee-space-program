using Apogee.Game.Audio;
using Apogee.Game.Autoload;
using Apogee.Game.Bridge;
using Apogee.SimCore.Career;
using Apogee.SimCore.Celestial;
using Apogee.SimCore.Control;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Authoritative Flight Scene Controller uniting all Milestone 1 &amp; Milestone 2 systems:
/// - 64-bit SoI-relative spacecraft state + 500 m Floating Origin recentering
/// - Compound Jolt RigidBody3D active vessel + Runway horizontal spaceplane launch + Lifting wings/jets
/// - 6-DOF RCS translation (R + IJKL/HN) + Apogee Station Alpha live orbital target + Magnetic Capture &amp; Hard-Dock/Undock
/// - Real-time procedural DSP FlightAudioEngine (vacuum-muffled roar, jet whine, RCS puffs, plasma crackle, staging/docking)
/// - Playable 3D Astronaut EVA (V: Go EVA, F: Plant Persistent Flag, B: Board Capsule)
/// - Live Career Contract verification &amp; Funds/Science payouts
/// - On-Rails Analytical Time Warp (1x -> 100,000x), SoI transitions, 3D Map View, Maneuver Nodes, Science, QuickSave/QuickLoad
/// </summary>
public partial class FlightController : Node3D
{
    private const double FloatingOriginThresholdMeters = 500.0;
    private static readonly double[] RailWarpLevels = [1.0, 5.0, 10.0, 50.0, 100.0, 1000.0, 10_000.0, 100_000.0];
    private static readonly double[] PhysicsWarpLevels = [1.0, 2.0, 3.0, 4.0];

    private SolarSystem _system = null!;
    private CelestialBody _currentBody = null!;
    private VesselGraph _vesselGraph = null!;
    private VesselNode3D _vesselNode = null!;
    private PlanetQuadSphere _planetRenderer = null!;
    private MapViewController _mapView = null!;
    private FlightHud _hud = null!;
    private FlightAudioEngine _audio = null!;
    private EvaController? _evaNode;
    private readonly SasController _sas = new();
    private readonly List<ScienceReport> _storedScienceReports = [];
    private readonly List<ScienceReport> _transmittedScienceReports = [];
    private readonly HashSet<string> _bodiesVisited = new(StringComparer.OrdinalIgnoreCase);

    // Live orbital target station ("Apogee Station Alpha" in 100 km circular Aurelia orbit)
    private VesselGraph _stationGraph = null!;
    private KeplerElements _stationOrbit;
    private VesselNode3D? _stationNode;
    private bool _stationDocked;
    private bool _hasDockedThisMission;
    private RendezvousTelemetry? _lastRendezvous;

    // Persistent planted flags rendered on current body
    private Node3D _flagsRoot = null!;

    // 64-bit authoritative state in _currentBody's inertial frame
    private double _ut;
    private double _met;
    private bool _launched;
    private bool _isLanded = true;
    private Vector3d _launchPadPosBodyFixed;
    private Vector3d _floatingOriginBodyRel;
    private Vector3d _vesselPosBodyRel;
    private Vector3d _vesselVelBodyRel;

    // On-rails analytical orbit
    private bool _onRails;
    private KeplerElements _railsOrbit;
    private int _warpIndex;
    private double _warpTargetUt = double.NaN;

    // Flight control & UI state
    private double _throttle;
    private int _nextStageToFire;
    private bool _rcsEnabled;
    private bool _rcsFiringNow;
    private bool _landingLegsDeployed;
    private bool _orbitalSpeedMode;
    private bool _showAgl = true;
    private bool _mapMode;
    private bool _isOnEva;
    private bool _hasGatheredScienceOnCurrentBody;
    private bool _achievedOrbitThisMission;
    private double _maxAltitude;
    private double _lastGLoad = 1.0;
    private double _lastDynamicPressure;
    private double _lastThermalFrac;
    private double _lastRocketThrottleAudio;
    private double _lastJetThrottleAudio;
    private int _prevDeployedChuteCount;
    private double _contractCheckCooldown;
    private double _hudScienceRefreshCooldown;

    // KSP Mod QoL & Automation Engines (MechJeb, Trajectories, BetterBurnTime, SCANsat, [x] Science!)
    private readonly FlightComputer _flightComputer = new();
    private AutopilotOutput _lastAutopilotOut;
    private BurnGuidanceTelemetry _lastBurnGuidance = new(false, 0.0, 0.0, false, 0.0, 0.0, 0.0, 0.0);
    private LandingPrediction? _lastLandingPrediction;
    private double _trajectoryPredictCooldown;
    private double _scanSatCooldown;
    private double _scienceLabCooldown = 20.0;
    private string _lastScienceAlertKey = "";

    private ManeuverNode? _activeManeuver;
    private List<ConicPatch> _cachedPatches = [];
    private double _patchRecomputeCooldown;

    // Decoupled stage debris
    private readonly List<(VesselNode3D Node, double Lifetime)> _debrisVessels = [];

    // Lighting, sky & camera
    private WorldEnvironment _worldEnv = null!;
    private DirectionalLight3D _sunLight = null!;
    private OmniLight3D _planetShineLight = null!;
    private Camera3D _flightCamera = null!;
    private float _camYaw = 0.7f;
    private float _camPitch = 0.28f;
    private float _camDist = 18.0f;
    private bool _camDragging;
    private Vector2 _lastMouse;

    public override void _Ready()
    {
        var session = GameSession.Instance;
        _system = session.SolarSystem;
        _currentBody = _system.Homeworld;
        _bodiesVisited.Add(_currentBody.Name);

        _vesselGraph = session.ActiveCraft?.Clone() ?? StarterCraftFactory.CreateOrbiter1(session.PartRegistry);
        _nextStageToFire = _vesselGraph.MaxStageIndex;
        _landingLegsDeployed = session.LaunchFromRunway || _vesselGraph.IsSpaceplane;

        _audio = new FlightAudioEngine
        {
            Name = "FlightAudioEngine",
            IsCrewedVessel = _vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0)
        };
        AddChild(_audio);

        SetupEnvironmentAndCamera();
        SetupPlanetAndMap();
        SetupTargetStation();
        SpawnVesselAtLaunchSite();
        SetupHud();
    }

    private void SetupEnvironmentAndCamera()
    {
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.28f, 0.56f, 0.90f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.35f, 0.42f, 0.55f),
            AmbientLightEnergy = 0.45f,
            GlowEnabled = true,
            GlowIntensity = 0.5f
        };
        _worldEnv = new WorldEnvironment { Environment = env };
        AddChild(_worldEnv);

        _sunLight = new DirectionalLight3D
        {
            LightEnergy = 2.4f,
            LightColor = new Color(1.0f, 0.96f, 0.90f),
            ShadowEnabled = false
        };
        AddChild(_sunLight);

        // PlanetShine mod: subtle planetary albedo bounce light illuminating underside of spacecraft in low orbit
        _planetShineLight = new OmniLight3D
        {
            Name = "PlanetShineAlbedoLight",
            LightEnergy = 0.75f,
            OmniRange = 80.0f,
            ShadowEnabled = false
        };
        AddChild(_planetShineLight);

        _flightCamera = new Camera3D { Fov = 58.0f, Near = 0.25f, Far = 60_000.0f, Current = true };
        AddChild(_flightCamera);

        _flagsRoot = new Node3D { Name = "PlantedFlagsRoot" };
        AddChild(_flagsRoot);
    }

    private void SetupPlanetAndMap()
    {
        _planetRenderer = new PlanetQuadSphere { Name = "PlanetRenderer" };
        AddChild(_planetRenderer);
        _planetRenderer.Initialize(_currentBody);

        _mapView = new MapViewController { Name = "MapView" };
        AddChild(_mapView);
        _mapView.Initialize(_system);
        _mapView.OnManeuverChanged += node =>
        {
            _activeManeuver = node;
            _patchRecomputeCooldown = 0.0;
        };
    }

    private void SetupTargetStation()
    {
        var reg = GameSession.Instance.PartRegistry;
        if (!reg.TryGet("docking_port_jr", out _))
            return;

        _stationGraph = StarterCraftFactory.CreateApogeeStationAlpha(reg);
        // 100 km circular equatorial orbit around Aurelia
        double rStation = _system.Homeworld.RadiusMeters + 100_000.0;
        _stationOrbit = new KeplerElements(
            SemiMajorAxis: rStation,
            Eccentricity: 0.0,
            Inclination: 0.0,
            LongitudeOfAscendingNode: 0.0,
            ArgumentOfPeriapsis: 0.0,
            MeanAnomalyAtEpoch: 0.22,
            Epoch: 0.0,
            GravitationalParameter: _system.Homeworld.GravitationalParameter);
    }

    private void SpawnVesselAtLaunchSite()
    {
        _vesselNode = new VesselNode3D { Name = "ActiveVessel" };
        AddChild(_vesselNode);
        _vesselNode.Initialize(_vesselGraph);

        var massProps = _vesselNode.MassProps;
        double padElevation = _currentBody.RadiusMeters + 12.0;

        bool runwayLaunch = GameSession.Instance.LaunchFromRunway;
        Vector3d padDir = _currentBody.RotateToInertial(Vector3d.UnitX, _ut).Normalized;
        var frame = CelestialBody.GetLocalSurfaceFrame(padDir);

        Quaterniond spawnQuat;
        double clearance;
        if (runwayLaunch)
        {
            // Place horizontally on Aurelia Runway facing East (-Z), dorsal (+Z local) pointing straight Up!
            clearance = 1.65;
            _vesselPosBodyRel = padDir * (padElevation + clearance) + frame.North * 58.0;
            // Right-handed basis: X = South (-North), Y (nose) = East, Z (dorsal wing normal) = Up
            spawnQuat = Quaterniond.FromBasis(-frame.North, frame.East, frame.Up);
        }
        else
        {
            clearance = -massProps.LowestPointLocalY + 0.15;
            _vesselPosBodyRel = padDir * (padElevation + clearance);
            spawnQuat = Quaterniond.FromToRotation(Vector3d.UnitY, padDir);
        }

        _vesselVelBodyRel = _currentBody.GetRotatingFrameVelocity(_vesselPosBodyRel);
        _floatingOriginBodyRel = _vesselPosBodyRel;
        _launchPadPosBodyFixed = _currentBody.RotateToBodyFixed(_vesselPosBodyRel, _ut);

        _vesselNode.Position = Vector3.Zero;
        _vesselNode.Quaternion = spawnQuat.ToGodot();
        _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
        _vesselNode.AngularVelocity = Vector3.Zero;

        _sas.SetMode(SasMode.StabilityAssist, spawnQuat);
        _isLanded = true;
        _launched = false;
        _throttle = 0.0;
    }

    private void SetupHud()
    {
        _hud = new FlightHud { Name = "FlightHud" };
        AddChild(_hud);

        _hud.OnToggleMap += ToggleMapView;
        _hud.OnStagePressed += FireNextStage;
        _hud.OnSasModeSelected += mode => _sas.SetMode(mode, _vesselNode.Quaternion.ToSim());
        _hud.OnAutopilotModeSelected += SelectAutopilotMode;
        _hud.OnToggleRcs += ToggleRcs;
        _hud.OnUndockPressed += UndockActiveVessel;
        _hud.OnToggleEva += ToggleEva;
        _hud.OnPlantFlag += PlantFlagOnEva;
        _hud.OnToggleMute += () => _audio.Muted = !_audio.Muted;
        _hud.OnToggleChatterer += () =>
        {
            _audio.ChattererEnabled = !_audio.ChattererEnabled;
            _hud.ShowBanner(_audio.ChattererEnabled ? "📻 Chatterer Radio Comms ON" : "📻 Chatterer Radio Comms OFF", 2.0);
        };
        _hud.OnWarpDelta += AdjustWarp;
        _hud.OnWarpToSpecial += StartWarpToSpecial;
        _hud.OnRunExperiment += RunScienceExperiment;
        _hud.OnRunAllScience += RunAllAvailableScience;
        _hud.OnQuickSave += PerformQuickSave;
        _hud.OnQuickLoad += PerformQuickLoad;
        _hud.OnRecoverVessel += RecoverVessel;
        _hud.OnRevertToVab += () => GameSession.Instance.GoToVab(GameSession.Instance.LaunchFromRunway);
        _hud.OnToggleLegs += () =>
        {
            _landingLegsDeployed = !_landingLegsDeployed;
            _hud.ShowBanner(_landingLegsDeployed ? "Landing Gear / Legs DEPLOYED" : "Landing Gear / Legs RETRACTED", 2.0);
        };
        _hud.OnToggleVelocityMode += () => _orbitalSpeedMode = !_orbitalSpeedMode;
        _hud.OnToggleAltitudeMode += () => _showAgl = !_showAgl;

        string site = GameSession.Instance.LaunchFromRunway ? "Aurelia Runway" : "Aurelia Pad";
        _hud.ShowBanner($"{_vesselGraph.Name} ready on {site} — Run Science on the right, then Z + SPACE to launch!", 5.5);
    }

    private void SelectAutopilotMode(AutopilotMode mode)
    {
        var session = GameSession.Instance;
        if (!FlightComputer.IsModeUnlocked(mode, session.TechTree, session.Mode))
        {
            string req = FlightComputer.GetRequiredTechName(mode);
            _hud.ShowBanner($"🔒 MechJeb {mode} requires researching '{req}' in R&D!", 3.5);
            return;
        }

        if (mode == AutopilotMode.CircularizeAtAp)
        {
            KeplerElements orbit = _cachedPatches.Count > 0
                ? _cachedPatches[0].Elements
                : OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
            var node = FlightComputer.CreateCircularizeAtApNode(orbit, _currentBody, _ut);
            if (node is null)
            {
                _hud.ShowBanner("Cannot compute Circularize-at-Ap node on current trajectory!", 2.5);
                return;
            }
            _activeManeuver = node;
            _patchRecomputeCooldown = 0.0;
        }

        _flightComputer.Mode = mode;
        if (mode != AutopilotMode.Off)
        {
            _sas.SetEnabled(true, _vesselNode.Quaternion.ToSim());
            _audio.TriggerChatterBurst();
        }
        _hud.ShowBanner(mode == AutopilotMode.Off ? "Flight Computer: Manual Control" : $"Flight Computer ENGAGED: {mode}", 2.5);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_mapMode)
            _mapView.HandleMapInput(@event);

        if (@event is InputEventMouseButton mb && !_mapMode)
        {
            if (mb.ButtonIndex == MouseButton.Right)
            {
                _camDragging = mb.Pressed;
                _lastMouse = mb.Position;
            }
            else if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
                _camDist = Mathf.Clamp(_camDist * 0.88f, 3.0f, 160.0f);
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
                _camDist = Mathf.Clamp(_camDist * 1.14f, 3.0f, 160.0f);
        }
        else if (@event is InputEventMouseMotion mm && _camDragging && !_mapMode)
        {
            Vector2 d = mm.Position - _lastMouse;
            _lastMouse = mm.Position;
            _camYaw -= d.X * 0.008f;
            _camPitch = Mathf.Clamp(_camPitch + d.Y * 0.008f, -1.45f, 1.45f);
        }
        else if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            switch (key.Keycode)
            {
                case Key.Space when !_isOnEva: FireNextStage(); break;
                case Key.Z when !_isOnEva: _throttle = 1.0; break;
                case Key.X when !_isOnEva: _throttle = 0.0; break;
                case Key.T when !_isOnEva:
                    _sas.SetEnabled(!_sas.Enabled, _vesselNode.Quaternion.ToSim());
                    _hud.ShowBanner(_sas.Enabled ? $"SAS ON ({_sas.Mode})" : "SAS OFF", 1.8);
                    break;
                case Key.R when !_isOnEva: ToggleRcs(); break;
                case Key.U when !_isOnEva: UndockActiveVessel(); break;
                case Key.V: ToggleEva(); break;
                case Key.B when _isOnEva: ToggleEva(); break;
                case Key.F when _isOnEva: PlantFlagOnEva(); break;
                case Key.G when !_isOnEva:
                    _landingLegsDeployed = !_landingLegsDeployed;
                    _hud.ShowBanner(_landingLegsDeployed ? "Landing Gear / Legs DEPLOYED" : "Landing Gear / Legs RETRACTED", 2.0);
                    break;
                case Key.M: ToggleMapView(); break;
                case Key.Period: AdjustWarp(+1); break;
                case Key.Comma: AdjustWarp(-1); break;
                case Key.F5: PerformQuickSave(); break;
                case Key.F9: PerformQuickLoad(); break;
            }
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_isOnEva)
        {
            if (Input.IsKeyPressed(Key.Shift))
                _throttle = System.Math.Clamp(_throttle + delta * 0.65, 0.0, 1.0);
            if (Input.IsKeyPressed(Key.Ctrl))
                _throttle = System.Math.Clamp(_throttle - delta * 0.65, 0.0, 1.0);
        }

        double pitchIn = !_isOnEva ? ((Input.IsKeyPressed(Key.W) ? -1.0 : 0.0) + (Input.IsKeyPressed(Key.S) ? 1.0 : 0.0)) : 0.0;
        double yawIn = !_isOnEva ? ((Input.IsKeyPressed(Key.D) ? -1.0 : 0.0) + (Input.IsKeyPressed(Key.A) ? 1.0 : 0.0)) : 0.0;
        double rollIn = !_isOnEva ? ((Input.IsKeyPressed(Key.Q) ? 1.0 : 0.0) + (Input.IsKeyPressed(Key.E) ? -1.0 : 0.0)) : 0.0;
        Vector3d pilotInput = new(pitchIn, rollIn, yawIn);

        // 6-DOF RCS translation keys (H/N Fore/Aft, I/K Dorsal/Ventral, J/L Port/Starboard)
        Vector3d rcsTranslateLocal = Vector3d.Zero;
        if (!_isOnEva && _rcsEnabled)
        {
            double tx = (Input.IsKeyPressed(Key.L) ? 1.0 : 0.0) - (Input.IsKeyPressed(Key.J) ? 1.0 : 0.0);
            double ty = (Input.IsKeyPressed(Key.H) ? 1.0 : 0.0) - (Input.IsKeyPressed(Key.N) ? 1.0 : 0.0);
            double tz = (Input.IsKeyPressed(Key.I) ? 1.0 : 0.0) - (Input.IsKeyPressed(Key.K) ? 1.0 : 0.0);
            rcsTranslateLocal = new Vector3d(tx, ty, tz);
        }

        double simDt = delta;
        if (_onRails)
        {
            StepOnRailsWarp(delta);
        }
        else
        {
            double physWarp = PhysicsWarpLevels[System.Math.Clamp(_warpIndex, 0, PhysicsWarpLevels.Length - 1)];
            simDt = delta * physWarp;
            StepOffRailsPhysics(simDt, pilotInput, rcsTranslateLocal);
        }

        if (_isOnEva && _evaNode is not null)
        {
            Vector3 camFwd = -_flightCamera.GlobalBasis.Z;
            Vector3 camRight = _flightCamera.GlobalBasis.X;
            _evaNode.StepEva(_currentBody, _ut, delta, _floatingOriginBodyRel, camFwd, camRight);
        }

        _ut += simDt;
        if (_launched)
            _met += simDt;

        UpdateSoITransitions();
        UpdateTargetStationAndDocking(simDt);
        UpdateDebris(delta);
        UpdateCareerContracts(delta);
        UpdateProceduralAudio();
        UpdateVisualsCameraAndHud((float)delta);
    }

    private void StepOnRailsWarp(double realDelta)
    {
        double warp = RailWarpLevels[System.Math.Clamp(_warpIndex, 0, RailWarpLevels.Length - 1)];
        double dt = realDelta * warp;

        if (!double.IsNaN(_warpTargetUt))
        {
            double remaining = _warpTargetUt - _ut;
            if (remaining <= 0.0)
            {
                ExitRailsWarp();
                _warpTargetUt = double.NaN;
                _hud.ShowBanner("Warp Complete!", 2.5);
                return;
            }
            if (dt > remaining)
                dt = remaining;
        }

        double nextUt = _ut + dt;
        var (pos, vel) = OrbitSolver.ToStateVectors(_railsOrbit, nextUt);
        _vesselPosBodyRel = pos;
        _vesselVelBodyRel = vel;
        _floatingOriginBodyRel = pos;

        _vesselNode.Position = Vector3.Zero;
        _vesselNode.LinearVelocity = vel.ToGodot();
        _vesselNode.AngularVelocity = Vector3.Zero;
        _lastRocketThrottleAudio = 0.0;
        _lastJetThrottleAudio = 0.0;
        _rcsFiringNow = false;

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(pos);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(pos, nextUt);
        if ((_currentBody.Atmosphere.HasAtmosphere && altAsl < _currentBody.Atmosphere.HeightMeters) || altAgl < 4_000.0)
        {
            ExitRailsWarp();
            _hud.ShowBanner("Atmospheric / Low-Altitude Entry — Returning to 1x Physics", 3.0);
        }
    }

    private void StepOffRailsPhysics(double dt, Vector3d pilotInput, Vector3d rcsTranslateLocal)
    {
        _vesselPosBodyRel = _floatingOriginBodyRel + _vesselNode.Position.ToSim();
        _vesselVelBodyRel = _vesselNode.LinearVelocity.ToSim();

        if (_vesselNode.Position.LengthSquared() > FloatingOriginThresholdMeters * FloatingOriginThresholdMeters)
        {
            Vector3 shift = _vesselNode.Position;
            _floatingOriginBodyRel += shift.ToSim();
            _vesselNode.Position = Vector3.Zero;
            foreach (var (deb, _) in _debrisVessels)
            {
                if (IsInstanceValid(deb))
                    deb.Position -= shift;
            }
            if (_stationNode is not null && IsInstanceValid(_stationNode))
                _stationNode.Position -= shift;
        }

        _vesselNode.SyncMassProperties();
        var massProps = _vesselNode.MassProps;
        Quaterniond ori = _vesselNode.Quaternion.ToSim().Normalized;

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        _maxAltitude = System.Math.Max(_maxAltitude, altAsl);

        if (_currentBody.IsHomeworld && altAsl > 35_000.0 && !_orbitalSpeedMode)
            _orbitalSpeedMode = true;

        double pressureAtm = _currentBody.Atmosphere.GetPressureAtm(altAsl);
        Vector3d surfaceVel = _currentBody.GetRotatingFrameVelocity(_vesselPosBodyRel);
        Vector3d airRelVel = _vesselVelBodyRel - surfaceVel;
        double soundSpeed = _currentBody.Atmosphere.GetSpeedOfSound(altAsl);
        double mach = airRelVel.Length / System.Math.Max(10.0, soundSpeed);

        Vector3d gravityAccel = _currentBody.GetGravityAcceleration(_vesselPosBodyRel);
        Vector3d gravityForce = gravityAccel * massProps.TotalMassKg;

        // 1. Solar power trickle recharge
        double solarGen = _vesselGraph.Parts.Sum(p => p.Definition.SolarPowerPerSec) * dt;
        if (solarGen > 0.0)
        {
            foreach (var p in _vesselGraph.Parts.Where(p => p.GetMaxResource("ElectricCharge") > 0))
                p.Resources["ElectricCharge"] = System.Math.Min(p.GetMaxResource("ElectricCharge"), p.GetResource("ElectricCharge") + solarGen);
        }

        // 1.5. Career-Gated MechJeb Flight Computer Guidance (Ascent, Auto-Node, Circularize, Suicide Burn)
        KeplerElements liveOrbit = _cachedPatches.Count > 0
            ? _cachedPatches[0].Elements
            : OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
        _lastAutopilotOut = _flightComputer.ComputeStep(
            _currentBody, _vesselPosBodyRel, _vesselVelBodyRel, ori,
            liveOrbit, _vesselGraph, _activeManeuver, _lastBurnGuidance, _ut, _isLanded);
        if (_lastAutopilotOut.Active)
        {
            if (_lastAutopilotOut.ThrottleOverride is { } thrOv)
                _throttle = thrOv;
            if (_lastAutopilotOut.RequestAutoStage && _nextStageToFire >= 0)
                FireNextStage();
        }
        else if (_lastAutopilotOut.ThrottleOverride is { } cutoffThr)
        {
            _throttle = cutoffThr;
        }

        // 2. Engine thrust (liquid rockets, SRBs, Nuclear LV-N, Hall-Effect Ion, and air-breathing turbojets)
        Vector3d totalThrustWorld = Vector3d.Zero;
        double activeGimbalTorqueNm = 0.0;
        double rocketAudioSum = 0.0;
        double jetAudioSum = 0.0;
        Vector3d noseDirWorld = ori.Rotate(Vector3d.UnitY).Normalized;

        foreach (var part in _vesselGraph.Parts)
        {
            part.CurrentThrottleFraction = 0.0;
            if (!part.IsEngineActive || part.Definition.Engine is not { } eng)
                continue;

            if (_vesselGraph.TryConsumeEnginePropellant(part, _throttle, dt, out double frac, pressureAtm))
            {
                double scaleSq = part.ScaleFactor * part.ScaleFactor;
                double thrustN = eng.GetThrustNewtonsAtPressure(pressureAtm, mach) * scaleSq * frac;
                if (thrustN > 1.0)
                {
                    part.CurrentThrottleFraction = frac;
                    totalThrustWorld += noseDirWorld * thrustN;
                    if (eng.RequiresIntakeAir) jetAudioSum = System.Math.Max(jetAudioSum, frac);
                    else rocketAudioSum = System.Math.Max(rocketAudioSum, frac);

                    if (eng.GimbalRangeDeg > 0.0)
                    {
                        double leverArm = System.Math.Max(1.0, (part.LocalPosition - massProps.CenterOfMassLocal).Length);
                        activeGimbalTorqueNm += thrustN * System.Math.Sin(eng.GimbalRangeDeg * AstroConstants.DegToRad) * leverArm;
                    }
                }
            }
        }
        _lastRocketThrottleAudio = rocketAudioSum;
        _lastJetThrottleAudio = jetAudioSum;

        if (totalThrustWorld.LengthSquared > 100.0)
            _launched = true;

        // 3. 6-DOF RCS Translation & Attitude Assist
        Vector3d rcsForceWorld = Vector3d.Zero;
        double rcsTorqueAuthority = 0.0;
        _rcsFiringNow = false;
        if (_rcsEnabled && _vesselGraph.HasRcsThrusters)
        {
            double maxRcsN = _vesselGraph.TotalRcsThrustNewtons;
            if (rcsTranslateLocal.LengthSquared > 0.01)
            {
                Vector3d dirLocal = rcsTranslateLocal.Normalized;
                if (_vesselGraph.TryConsumeRcsPropellant(maxRcsN, dt, out double frac))
                {
                    rcsForceWorld = ori.Rotate(dirLocal) * (maxRcsN * frac);
                    _rcsFiringNow = true;
                }
            }
            if (_vesselGraph.Parts.Sum(p => p.GetResource("MonoPropellant")) > 0.1)
                rcsTorqueAuthority = maxRcsN * 1.4;
        }

        // 4. SAS PID Attitude Controller (or MechJeb Autopilot Target Heading)
        Vector3d? sasTargetDir = _lastAutopilotOut.Active && _lastAutopilotOut.TargetHeadingWorld is { } mjDir
            ? mjDir
            : ResolveSasTargetDirection(_vesselPosBodyRel, _vesselVelBodyRel, airRelVel);
        double totalControlTorqueNm = massProps.TotalReactionWheelTorqueNm + activeGimbalTorqueNm + rcsTorqueAuthority;
        Vector3d ctrlCmd = _sas.ComputeTorqueCommand(
            ori,
            _vesselNode.AngularVelocity.ToSim(),
            pilotInput,
            sasTargetDir,
            massProps.InertiaTensorLocal.Diagonal,
            totalControlTorqueNm);

        if (_rcsEnabled && rcsTorqueAuthority > 0.0 && ctrlCmd.LengthSquared > 0.15)
        {
            if (_vesselGraph.TryConsumeRcsPropellant(rcsTorqueAuthority * 0.15, dt, out _))
                _rcsFiringNow = true;
        }

        // 5. Aerodynamics, Lifting Wings, Elevons, Parachutes, and Reentry Thermal Heating
        var aero = AeroThermalModel.Step(
            _vesselGraph,
            massProps,
            _currentBody.Atmosphere,
            altAsl,
            altAgl,
            airRelVel,
            ori,
            dt,
            controlSurfaceInputLocal: ctrlCmd);

        _lastDynamicPressure = aero.DynamicPressurePa;
        _lastThermalFrac = aero.MaxThermalFraction;

        // Trigger procedural parachute pop sound when any canopy deploys
        int deployedChutes = _vesselGraph.Parts.Count(p => p.ParachuteState is ParachuteState.SemiDeployed or ParachuteState.FullyDeployed);
        if (deployedChutes > _prevDeployedChuteCount)
            _audio.TriggerParachutePop();
        _prevDeployedChuteCount = deployedChutes;

        if (aero.OverheatedPartIds.Count > 0)
        {
            foreach (string id in aero.OverheatedPartIds)
                _vesselGraph.RemoveSubtree(id);
            _hud.ShowBanner("OVERHEAT! Parts destroyed during atmospheric reentry!", 4.0);
            if (_vesselGraph.PartCount == 0)
            {
                RecoverVessel();
                return;
            }
            _vesselNode.RebuildCompoundBody();
        }

        Vector3d controlTorqueWorld = ori.Rotate(ctrlCmd * totalControlTorqueNm);

        // 6. Terrain Contact / Runway Rolling / Liftoff
        double lowestPartClearance = GameSession.Instance.LaunchFromRunway && _isLanded
            ? 1.65
            : -massProps.LowestPointLocalY + (_landingLegsDeployed ? 0.45 : 0.12);

        Vector3d surfaceNormal = _vesselPosBodyRel.Normalized;
        double terrainRadius = _currentBody.GetSurfaceRadiusAt(_currentBody.RotateToBodyFixed(surfaceNormal, _ut));
        double currentRadius = _vesselPosBodyRel.Length;
        double penetration = (terrainRadius + lowestPartClearance) - currentRadius;

        Vector3d nonGravForce = totalThrustWorld + rcsForceWorld + aero.NetForceWorld;
        _lastGLoad = StructuralStressModel.Evaluate(nonGravForce / massProps.TotalMassKg, aero.DynamicPressurePa).GLoad;

        if (penetration >= 0.0)
        {
            double radialSpeed = Vector3d.Dot(airRelVel, surfaceNormal);
            double outwardAccel = Vector3d.Dot(nonGravForce, surfaceNormal) / massProps.TotalMassKg;
            double gravMag = gravityAccel.Length;
            bool hasWheels = _vesselGraph.Parts.Any(p => p.Definition.IsLandingGear);

            if (outwardAccel > gravMag * 1.02 && radialSpeed >= -0.5)
            {
                // Liftoff from pad OR wing-lift takeoff from runway!
                _isLanded = false;
                _vesselNode.ApplyCentralForce((gravityForce + nonGravForce).ToGodot());
                _vesselNode.ApplyTorque((controlTorqueWorld + aero.NetTorqueWorld).ToGodot());
            }
            else
            {
                if (!_isLanded && System.Math.Abs(radialSpeed) > (hasWheels ? 24.0 : 16.0))
                    _hud.ShowBanner($"HARD IMPACT ({System.Math.Abs(radialSpeed):F1} m/s)!", 4.5);

                _isLanded = true;
                Vector3d clampedPos = surfaceNormal * (terrainRadius + lowestPartClearance);
                _vesselNode.Position = (clampedPos - _floatingOriginBodyRel).ToGodot();

                if (hasWheels && totalThrustWorld.LengthSquared > 500.0)
                {
                    // Smooth low-friction runway takeoff acceleration roll!
                    Vector3d tangentialForce = Vector3d.ProjectOnPlane(nonGravForce, surfaceNormal);
                    Vector3d rollVel = _vesselVelBodyRel + (tangentialForce / massProps.TotalMassKg) * dt;
                    double vInRoll = Vector3d.Dot(rollVel - surfaceVel, surfaceNormal);
                    if (vInRoll < 0.0) rollVel -= surfaceNormal * vInRoll;
                    _vesselNode.LinearVelocity = rollVel.ToGodot();
                    _vesselNode.ApplyTorque((controlTorqueWorld + aero.NetTorqueWorld).ToGodot());
                }
                else
                {
                    Vector3d dampedVel = surfaceVel + airRelVel * System.Math.Max(0.0, 1.0 - dt * 8.0);
                    double vIn = Vector3d.Dot(dampedVel - surfaceVel, surfaceNormal);
                    if (vIn < 0.0) dampedVel -= surfaceNormal * vIn;
                    _vesselNode.LinearVelocity = dampedVel.ToGodot();
                    _vesselNode.AngularVelocity = _vesselNode.AngularVelocity * (float)System.Math.Max(0.0, 1.0 - dt * 8.0);
                }

                _lastGLoad = gravMag / AstroConstants.StandardGravity;
            }
        }
        else
        {
            _isLanded = false;
            _vesselNode.ApplyCentralForce((gravityForce + nonGravForce).ToGodot());
            _vesselNode.ApplyTorque((controlTorqueWorld + aero.NetTorqueWorld).ToGodot());
        }

        Vector3d airVelLocal = ori.Conjugate.Rotate(airRelVel);
        _vesselNode.UpdatePartVisuals(pressureAtm, ctrlCmd, _landingLegsDeployed, (float)dt, _rcsFiringNow, _lastThermalFrac, airVelLocal);
    }

    private void UpdateTargetStationAndDocking(double dt)
    {
        if (_stationGraph is null || _stationDocked || !_currentBody.IsHomeworld)
        {
            _lastRendezvous = null;
            if (_stationNode is not null && IsInstanceValid(_stationNode))
                _stationNode.Visible = false;
            return;
        }

        var (stPos, stVel) = OrbitSolver.ToStateVectors(_stationOrbit, _ut);
        Quaterniond stOri = Quaterniond.FromAxisAngle(Vector3d.UnitX, System.Math.PI);

        var telem = DockingSystem.Evaluate(
            _vesselGraph, _vesselPosBodyRel, _vesselVelBodyRel, _vesselNode.Quaternion.ToSim(),
            _stationGraph, stPos, stVel, stOri);
        _lastRendezvous = telem;

        // Render live 3D Apogee Station Alpha when within 15 km
        if (telem.DistanceMeters < 15_000.0)
        {
            if (_stationNode is null || !IsInstanceValid(_stationNode))
            {
                _stationNode = new VesselNode3D { Name = "ApogeeStationAlpha" };
                AddChild(_stationNode);
                _stationNode.Initialize(_stationGraph);
                _stationNode.Freeze = true;
            }
            _stationNode.Visible = true;
            _stationNode.Position = (stPos - _floatingOriginBodyRel).ToGodot();
            _stationNode.Quaternion = stOri.ToGodot();

            if (!_onRails && telem.WithinMagneticCapture)
            {
                Vector3d magForce = DockingSystem.ComputeMagneticCaptureForce(telem);
                _vesselNode.ApplyCentralForce(magForce.ToGodot());

                if (telem.ReadyToHardDock && telem.ActivePortId is not null && telem.TargetPortId is not null)
                {
                    if (_vesselGraph.DockWith(_stationGraph, telem.ActivePortId, telem.TargetPortId))
                    {
                        _stationDocked = true;
                        _hasDockedThisMission = true;
                        _stationNode.QueueFree();
                        _stationNode = null;
                        _vesselNode.RebuildCompoundBody();
                        _audio.TriggerDockingClank();
                        _hud.ShowBanner("★ HARD DOCK CONFIRMED WITH APOGEE STATION ALPHA!", 5.0);
                    }
                }
            }
        }
        else if (_stationNode is not null && IsInstanceValid(_stationNode))
        {
            _stationNode.Visible = false;
        }
    }

    private void UndockActiveVessel()
    {
        var dockedPort = _vesselGraph.Parts.FirstOrDefault(p => p.IsDockedConnection);
        if (dockedPort is null)
            return;

        var separated = _vesselGraph.UndockPort(dockedPort.InstanceId);
        if (separated is null)
            return;

        _stationGraph = separated;
        _stationGraph.Name = "Apogee Station Alpha";
        _stationOrbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel + Vector3d.UnitY * 4.0, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
        _stationDocked = false;

        _vesselNode.RebuildCompoundBody();
        _vesselNode.ApplyCentralImpulse((_vesselNode.Quaternion.ToSim().Rotate(-Vector3d.UnitY) * 800.0).ToGodot());
        _audio.TriggerStagingThump();
        _hud.ShowBanner("Undocked cleanly from Apogee Station Alpha!", 3.5);
    }

    private void ToggleRcs()
    {
        if (!_vesselGraph.HasRcsThrusters)
        {
            _hud.ShowBanner("No RV-105 RCS Thruster Blocks installed on this craft!", 2.5);
            return;
        }
        _rcsEnabled = !_rcsEnabled;
        _hud.ShowBanner(_rcsEnabled ? "RCS ON — Translate with IJKL / HN" : "RCS OFF", 2.0);
    }

    private void ToggleEva()
    {
        if (_onRails)
        {
            _hud.ShowBanner("Exit Time Warp (1x) before going EVA!", 2.0);
            return;
        }

        if (!_isOnEva)
        {
            if (!_vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0))
            {
                _hud.ShowBanner("Unmanned probe has no crew cabin for EVA!", 2.5);
                return;
            }
            var session = GameSession.Instance;
            if (!_isLanded && !session.Facilities.CanDoOrbitalEva(session.Mode))
            {
                _hud.ShowBanner("🔒 Upgrade Astronaut Complex to Level 2 for Orbital EVA!", 3.5);
                return;
            }
            var cmdr = session.CrewRoster.GetActiveCommander();
            _evaNode = new EvaController { Name = "EvaAstronaut" };
            AddChild(_evaNode);
            Vector3d sideDir = CelestialBody.GetLocalSurfaceFrame(_vesselPosBodyRel).East;
            _evaNode.SpawnFromVessel(cmdr, _vesselPosBodyRel, _vesselVelBodyRel, _floatingOriginBodyRel, sideDir);
            _isOnEva = true;
            cmdr.EvaCount++;
            _camDist = 7.0f;
            _hudScienceRefreshCooldown = 0.0;
            _hud.ShowBanner($"{cmdr.Name} on EVA! WASD Move • Shift/Ctrl Jetpack • F Plant Flag • B Board", 5.0);
        }
        else if (_evaNode is not null)
        {
            double distToCraft = Vector3d.Distance(_evaNode.PositionBodyRel, _vesselPosBodyRel);
            if (distToCraft > 8.0)
            {
                _hud.ShowBanner($"Move closer to spacecraft to board ({distToCraft:F1} m away, need < 8 m)", 2.5);
                return;
            }
            _evaNode.Astronaut.IsOnEva = false;
            _evaNode.QueueFree();
            _evaNode = null;
            _isOnEva = false;
            _camDist = 18.0f;
            _hudScienceRefreshCooldown = 0.0;
            _hud.ShowBanner("Astronaut boarded command pod.", 2.5);
        }
    }

    private void PlantFlagOnEva()
    {
        if (!_isOnEva || _evaNode is null)
            return;
        if (!_evaNode.IsSurfaceGrounded)
        {
            _hud.ShowBanner("Land on planetary surface before planting a flag!", 2.5);
            return;
        }

        Vector3d bodyFixedDir = _currentBody.RotateToBodyFixed(_evaNode.PositionBodyRel.Normalized, _ut);
        var flag = GameSession.Instance.CrewRoster.PlantFlag(
            _currentBody.Id,
            _currentBody.Name,
            bodyFixedDir,
            $"{_currentBody.Name} Site",
            $"Apogee Expedition — {_vesselGraph.Name}",
            _evaNode.Astronaut,
            _ut);

        var flagVisual = EvaController.CreatePlantedFlagVisual(flag.PlaqueTitle);
        flagVisual.Position = _evaNode.Position;
        flagVisual.Quaternion = _evaNode.Quaternion;
        _flagsRoot.AddChild(flagVisual);

        _hud.ShowBanner($"⚑ FLAG PLANTED ON {_currentBody.Name.ToUpper()} by {flag.AstronautName}!", 4.5);
        _contractCheckCooldown = 0.0;
    }

    private void UpdateCareerContracts(double dt)
    {
        var session = GameSession.Instance;

        // 0. Kerbal Alarm Clock: check every physics step so high Time Warp stops right on time!
        var firedAlarms = session.Alarms.PollTriggered(_ut);
        if (firedAlarms.Count > 0)
        {
            ExitRailsWarp();
            _warpTargetUt = double.NaN;
            session.SaveCareerToDisk();
            _audio.TriggerChatterBurst();
            _hud.ShowBanner($"⏰ ALARM: {firedAlarms[0].Title} — Time Warp Halted!", 5.0);
        }

        // SCANsat Orbital Mapping Sweep (active when carrying radar/multispectral scanners in orbit)
        _scanSatCooldown -= dt;
        if (_scanSatCooldown <= 0.0)
        {
            _scanSatCooldown = 0.6;
            var scanners = _vesselGraph.GetActiveScannerTypes();
            if (scanners.Count > 0)
            {
                foreach (var st in scanners)
                {
                    var rewards = session.ScanSat.SampleOrbitSwath(_currentBody, _vesselPosBodyRel, _ut, st);
                    foreach (var rew in rewards)
                    {
                        double scaledSci = System.Math.Round(rew.ScienceReward * session.Strategies.TransmittedScienceMultiplier, 1);
                        session.AwardCareerRewards(0.0, scaledSci, 3.0);
                        _audio.TriggerChatterBurst(forceProbeBeep: true);
                        _hud.ShowBanner($"🛰 SCANSAT {rew.BodyName} ({rew.ScanType}) {rew.PercentThreshold}% MAPPED! (+{scaledSci:F1} Sci)", 5.0);
                    }
                }
            }
            if (_hud.ScanSatWindow.Visible)
                _hud.ScanSatWindow.RefreshMap(session.ScanSat, _currentBody, _vesselPosBodyRel, _ut);
        }

        // MPL-LG-2 Orbital Science Lab passive orbital research generation
        if (_vesselGraph.HasScienceLab && !_isLanded)
        {
            double altCheck = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
            if (!_currentBody.Atmosphere.HasAtmosphere || altCheck >= _currentBody.Atmosphere.HeightMeters)
            {
                _scienceLabCooldown -= dt;
                if (_scienceLabCooldown <= 0.0)
                {
                    _scienceLabCooldown = 20.0;
                    double ec = _vesselGraph.Parts.Sum(p => p.GetResource("ElectricCharge"));
                    if (ec >= 5.0)
                    {
                        double labSci = System.Math.Round(0.8 * _currentBody.ScienceMultiplierSpaceLow, 1);
                        session.AwardCareerRewards(0.0, labSci, 0.5);
                        _hud.ShowBanner($"🔬 MPL-LG-2 Orbital Lab Research: +{labSci:F1} Sci!", 3.0);
                    }
                }
            }
        }

        _contractCheckCooldown -= dt;
        if (_contractCheckCooldown > 0.0)
            return;
        _contractCheckCooldown = 0.75;

        KeplerElements orbit = _cachedPatches.Count > 0
            ? _cachedPatches[0].Elements
            : OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double surfaceSpeedMs = (_vesselVelBodyRel - _currentBody.GetRotatingFrameVelocity(_vesselPosBodyRel)).Length;
        double peAlt = orbit.PeriapsisAltitude(_currentBody.RadiusMeters);
        double apAlt = orbit.ApoapsisAltitude(_currentBody.RadiusMeters);
        bool isStableOrbit = !orbit.IsHyperbolic && peAlt >= (_currentBody.Atmosphere.HasAtmosphere ? _currentBody.Atmosphere.HeightMeters : 5_000.0);
        if (isStableOrbit && _currentBody.IsHomeworld)
            _achievedOrbitThisMission = true;

        double distFromPad = 0.0;
        if (_currentBody.IsHomeworld)
        {
            Vector3d curBodyFixed = _currentBody.RotateToBodyFixed(_vesselPosBodyRel, _ut);
            distFromPad = Vector3d.Distance(curBodyFixed, _launchPadPosBodyFixed);
        }

        // Final Frontier Mod: Award dynamic Astronaut Service Ribbons during crewed flight
        if (_vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0))
        {
            var cmdr = session.CrewRoster.GetActiveCommander();
            if (_lastGLoad > cmdr.MaxGLoadSurvived) cmdr.MaxGLoadSurvived = _lastGLoad;

            void TryRibbon(string id, string title, string code, string hex)
            {
                if (session.CrewRoster.AwardRibbon(cmdr, id, title, code, hex, _currentBody.Id, _ut))
                {
                    session.SaveCareerToDisk();
                    _hud.ShowBanner($"🎖 RIBBON EARNED ({cmdr.Name}): {title}!", 4.5);
                }
            }

            if (_launched && altAsl >= 500.0)
                TryRibbon("first_flight", "First Atmospheric Flight", "FLT", "#62B6FF");
            if (_currentBody.IsHomeworld && altAsl >= 70_000.0)
                TryRibbon("karman_line", "Crossed Kármán Line (Space)", "SPC", "#9E7BFF");
            if (_currentBody.IsHomeworld && isStableOrbit)
                TryRibbon("aurelia_orbit", "Orbital Astronaut", "ORB", "#FFD147");
            if (_hasDockedThisMission)
                TryRibbon("docking_ace", "Orbital Docking Ace", "DCK", "#4CE8C4");
            if (_lastGLoad >= 6.0 && !_isLanded)
                TryRibbon("high_g_6", "High-G Survivor (6G+)", "6G+", "#FF6B5A");
            if (string.Equals(_currentBody.Id, "selene", StringComparison.OrdinalIgnoreCase))
                TryRibbon("selene_soi", "Selene Lunar Explorer", "SLN", "#D8DEE9");
            if (string.Equals(_currentBody.Id, "mintaka", StringComparison.OrdinalIgnoreCase))
                TryRibbon("mintaka_soi", "Mintaka Deep-Space Explorer", "MNT", "#88E5FF");
        }

        double lunarMult = !_currentBody.IsHomeworld ? session.Strategies.LunarRewardMultiplier : 1.0;

        // 1. Evaluate automatic World-Firsts Record-Keeping Society milestones
        var worldFirsts = session.WorldFirsts.Evaluate(_currentBody.Id, altAsl, surfaceSpeedMs, distFromPad, isStableOrbit);
        foreach (var wf in worldFirsts)
        {
            double wfFunds = System.Math.Round(wf.RewardFunds * lunarMult);
            double wfSci = System.Math.Round(wf.RewardScience * lunarMult, 1);
            session.AwardCareerRewards(wfFunds, wfSci, wf.RewardReputation);
            _audio.TriggerChatterBurst();
            _hud.ShowBanner($"★ WORLD FIRST: {wf.Title} (+${wfFunds:N0}, +{wfSci:F1} Sci, +{wf.RewardReputation:F0} Rep)!", 5.0);
        }

        // 2. Evaluate active Mission Control contracts (including SCANsat mapping coverage!)
        double maxScanPct = System.Math.Max(
            session.ScanSat.GetCoveragePercent(_currentBody.Id, ScanType.Altimetry),
            session.ScanSat.GetCoveragePercent(_currentBody.Id, ScanType.Biome));

        var snap = new FlightContractSnapshot(
            CurrentBodyId: _currentBody.Id,
            AltitudeAslMeters: altAsl,
            SurfaceSpeedMs: surfaceSpeedMs,
            PeriapsisAltitudeMeters: peAlt,
            ApoapsisAltitudeMeters: apAlt,
            IsHyperbolic: orbit.IsHyperbolic,
            IsLanded: _isLanded,
            MaxAltitudeMeters: _maxAltitude,
            HasDockedThisMission: _hasDockedThisMission,
            HasGatheredScienceOnBodyThisMission: _hasGatheredScienceOnCurrentBody,
            ActiveVesselPartIds: _vesselGraph.GetPartIdSet(),
            BodiesWithPlantedFlags: session.CrewRoster.GetBodiesWithFlags(),
            ScanCoveragePercentOnBody: maxScanPct);

        var completed = session.Contracts.EvaluateFlight(snap, session.Reputation);
        foreach (var c in completed)
        {
            double cMult = !string.Equals(c.TargetBodyId, "aurelia", StringComparison.OrdinalIgnoreCase)
                ? session.Strategies.LunarRewardMultiplier
                : 1.0;
            double cFunds = System.Math.Round(c.RewardFunds * cMult);
            double cSci = System.Math.Round(c.RewardScience * cMult, 1);
            session.AwardCareerRewards(cFunds, cSci, c.RewardReputation);
            _audio.TriggerChatterBurst();
            _hud.ShowBanner($"★ CONTRACT COMPLETE: {c.Title} (+${cFunds:N0}, +{cSci:F0} Sci, +{c.RewardReputation:F0} Rep)!", 5.5);
        }
    }

    private void UpdateProceduralAudio()
    {
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        _audio.RocketThrottle = (float)_lastRocketThrottleAudio;
        _audio.JetThrottle = (float)_lastJetThrottleAudio;
        _audio.PressureAtm = (float)_currentBody.Atmosphere.GetPressureAtm(altAsl);
        _audio.RcsActivity = _rcsFiringNow || (_evaNode?.IsJetpackFiring ?? false) ? 1.0f : 0.0f;
        _audio.DynamicPressureKpa = (float)(_lastDynamicPressure / 1000.0);
        _audio.ThermalFraction = (float)_lastThermalFrac;
    }

    private Vector3d? ResolveSasTargetDirection(Vector3d relPos, Vector3d orbitalVel, Vector3d airRelVel)
    {
        Vector3d refVel = _orbitalSpeedMode ? orbitalVel : airRelVel;
        if (refVel.Length < 1.5 && _sas.Mode != SasMode.Maneuver)
            return null;

        var frame = OrbitSolver.ComputeOrbitalFrame(relPos, orbitalVel.Length > 1.0 ? orbitalVel : Vector3d.UnitZ);

        return _sas.Mode switch
        {
            SasMode.Prograde => refVel.Normalized,
            SasMode.Retrograde => -refVel.Normalized,
            SasMode.Normal => frame.Normal,
            SasMode.AntiNormal => -frame.Normal,
            SasMode.RadialOut => frame.RadialOut,
            SasMode.RadialIn => -frame.RadialOut,
            SasMode.Maneuver when _activeManeuver is not null =>
                _activeManeuver.GetInertialDeltaV(relPos, orbitalVel).Normalized,
            _ => null
        };
    }

    private void UpdateSoITransitions()
    {
        foreach (var child in _currentBody.Children)
        {
            var (cPos, cVel) = child.GetRelativeStateAt(_ut);
            double dist = Vector3d.Distance(_vesselPosBodyRel, cPos);
            if (dist < child.SphereOfInfluenceRadius * 0.995)
            {
                _currentBody = child;
                _bodiesVisited.Add(child.Name);
                _hasGatheredScienceOnCurrentBody = false;
                _vesselPosBodyRel -= cPos;
                _vesselVelBodyRel -= cVel;
                _floatingOriginBodyRel = _vesselPosBodyRel;
                _vesselNode.Position = Vector3.Zero;
                _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
                _planetRenderer.Initialize(_currentBody);
                if (_onRails)
                    _railsOrbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
                _patchRecomputeCooldown = 0.0;
                _contractCheckCooldown = 0.0;
                _hudScienceRefreshCooldown = 0.0;
                _hud.ShowBanner($"Entered Sphere of Influence: {_currentBody.Name}!", 4.5);
                return;
            }
        }

        if (_currentBody.Parent is not null &&
            double.IsFinite(_currentBody.SphereOfInfluenceRadius) &&
            _vesselPosBodyRel.Length > _currentBody.SphereOfInfluenceRadius * 1.005)
        {
            var (bPos, bVel) = _currentBody.GetRelativeStateAt(_ut);
            _currentBody = _currentBody.Parent;
            _bodiesVisited.Add(_currentBody.Name);
            _hasGatheredScienceOnCurrentBody = false;
            _vesselPosBodyRel = bPos + _vesselPosBodyRel;
            _vesselVelBodyRel = bVel + _vesselVelBodyRel;
            _floatingOriginBodyRel = _vesselPosBodyRel;
            _vesselNode.Position = Vector3.Zero;
            _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
            _planetRenderer.Initialize(_currentBody);
            if (_onRails)
                _railsOrbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
            _patchRecomputeCooldown = 0.0;
            _contractCheckCooldown = 0.0;
            _hudScienceRefreshCooldown = 0.0;
            _hud.ShowBanner($"Escaped into Sphere of Influence: {_currentBody.Name}!", 4.5);
        }
    }

    private void FireNextStage()
    {
        if (_onRails)
        {
            _hud.ShowBanner("Exit Time Warp (1x) before staging!", 2.0);
            return;
        }
        if (_nextStageToFire < 0)
            return;

        int stage = _nextStageToFire;
        _nextStageToFire--;
        _launched = true;
        _audio.TriggerStagingThump();

        var detached = _vesselGraph.ActivateStage(stage);
        if (detached.Count > 0)
        {
            var session = GameSession.Instance;
            Quaterniond ori = _vesselNode.Quaternion.ToSim();
            double distFromPad = _currentBody.IsHomeworld
                ? Vector3d.Distance(_currentBody.RotateToBodyFixed(_vesselPosBodyRel, _ut), _launchPadPosBodyFixed)
                : 0.0;

            foreach (var (debGraph, localImpulse) in detached)
            {
                var debNode = new VesselNode3D { Name = $"Debris_S{stage}" };
                AddChild(debNode);
                debNode.Initialize(debGraph);
                debNode.Position = _vesselNode.Position;
                debNode.Quaternion = _vesselNode.Quaternion;
                debNode.LinearVelocity = _vesselNode.LinearVelocity;
                debNode.ApplyCentralImpulse(ori.Rotate(localImpulse).ToGodot());
                _debrisVessels.Add((debNode, 25.0));

                // StageRecovery mod: automatically recover boosters with chutes or probe + reserve fuel!
                if (session.Mode == GameMode.Career && _currentBody.IsHomeworld)
                {
                    var rec = StageRecoverySolver.EvaluateDetachedStage(
                        debGraph, _currentBody, distFromPad, session.Strategies.RecoveryRefundMultiplier);
                    if (rec.Recovered && rec.FundsRefunded > 0.0)
                    {
                        session.AwardCareerRewards(rec.FundsRefunded, 0.0, 1.0);
                        _hud.ShowBanner($"🪂 {rec.SummaryMessage}", 4.5);
                    }
                }
            }
            _vesselNode.RebuildCompoundBody();
        }

        _hud.ShowBanner($"Stage {stage} Activated!", 2.0);
    }

    private void AdjustWarp(int deltaIndex)
    {
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        bool inSpace = !_currentBody.Atmosphere.HasAtmosphere || altAsl >= _currentBody.Atmosphere.HeightMeters;

        if (!inSpace || _isLanded || _isOnEva)
        {
            _onRails = false;
            _warpIndex = System.Math.Clamp(_warpIndex + deltaIndex, 0, PhysicsWarpLevels.Length - 1);
            return;
        }

        if (!_onRails && deltaIndex > 0)
        {
            _throttle = 0.0;
            _railsOrbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
            _onRails = true;
            _warpIndex = 1;
            _vesselNode.Freeze = true;
            return;
        }

        if (_onRails)
        {
            _warpIndex = System.Math.Clamp(_warpIndex + deltaIndex, 0, RailWarpLevels.Length - 1);
            if (_warpIndex == 0)
                ExitRailsWarp();
        }
    }

    private void ExitRailsWarp()
    {
        if (!_onRails) return;
        _onRails = false;
        _warpIndex = 0;
        _vesselNode.Freeze = false;
        _vesselNode.Position = Vector3.Zero;
        _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
        _vesselNode.AngularVelocity = Vector3.Zero;
    }

    private void StartWarpToSpecial(string target)
    {
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        if (_currentBody.Atmosphere.HasAtmosphere && altAsl < _currentBody.Atmosphere.HeightMeters)
        {
            _hud.ShowBanner("Climb above the atmosphere before using Orbital Warp!", 2.5);
            return;
        }

        KeplerElements orbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
        double targetUt = target switch
        {
            "Ap" => OrbitSolver.GetNextTimeAtTrueAnomaly(orbit, System.Math.PI, _ut + 5.0) - 20.0,
            "Pe" => OrbitSolver.GetNextTimeAtTrueAnomaly(orbit, 0.0, _ut + 5.0) - 20.0,
            "Node" when _activeManeuver is not null => _activeManeuver.BurnUt - 25.0,
            _ => double.NaN
        };

        if (double.IsNaN(targetUt) || targetUt <= _ut + 2.0)
        {
            _hud.ShowBanner($"Cannot warp to {target} right now.", 2.0);
            return;
        }

        _throttle = 0.0;
        _railsOrbit = orbit;
        _onRails = true;
        _vesselNode.Freeze = true;
        _warpTargetUt = targetUt;
        double span = targetUt - _ut;
        _warpIndex = span > 50_000 ? 6 : span > 5_000 ? 5 : span > 600 ? 4 : 3;
        _hud.ShowBanner($"Warping to {target} (T-{SimMathBridge.FormatDuration(span)})...", 2.5);
    }

    private void ToggleMapView()
    {
        _mapMode = !_mapMode;
        _mapView.SetMapActive(_mapMode);
        _flightCamera.Current = !_mapMode;
        _patchRecomputeCooldown = 0.0;
    }

    private void RunScienceExperiment(string expId, bool transmit)
    {
        var session = GameSession.Instance;
        var def = session.ScienceExperiments.FirstOrDefault(e => e.Id == expId);
        if (def is null) return;

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        var sit = ScienceLedger.ClassifySituation(_currentBody, altAsl, altAgl, _isLanded);
        string biome = ScienceLedger.ClassifyBiome(_currentBody, _vesselPosBodyRel, _ut);

        if (def.RequiresEva && !_isOnEva)
        {
            _hud.ShowBanner($"Go on EVA (V) to perform {def.Title}!", 2.5);
            return;
        }
        if (def.RequiresCrew && !_vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0))
        {
            _hud.ShowBanner($"{def.Title} requires a crewed command pod!", 2.5);
            return;
        }
        if (def.RequiresSurfaceSampleUnlock && !session.Facilities.CanTakeSurfaceSamples(session.Mode))
        {
            _hud.ShowBanner("🔒 Upgrade R&D to Level 2 to take Surface Samples!", 3.0);
            return;
        }
        if (!string.IsNullOrEmpty(def.RequiredPartId) && !_vesselGraph.HasPart(def.RequiredPartId))
        {
            string reqName = session.PartRegistry.TryGet(def.RequiredPartId, out var reqPart) ? reqPart.Name : def.RequiredPartId;
            _hud.ShowBanner($"Install '{reqName}' on your spacecraft to run {def.Title}!", 3.0);
            return;
        }
        if (!def.Situations.Contains(sit.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            _hud.ShowBanner($"{def.Title} cannot be run in situation: {sit}", 2.5);
            return;
        }

        if (transmit)
        {
            if (!_vesselGraph.HasAntenna)
            {
                _hud.ShowBanner("Install a Communotron-16 Antenna to transmit Science! (Use Keep instead)", 3.5);
                return;
            }
            double totalEc = _vesselGraph.Parts.Sum(p => p.GetResource("ElectricCharge"));
            if (totalEc < 3.0)
            {
                _hud.ShowBanner("Insufficient ElectricCharge to transmit Science! (Use Keep instead)", 3.0);
                return;
            }
            double remEc = 3.0;
            foreach (var p in _vesselGraph.Parts)
            {
                double avail = p.GetResource("ElectricCharge");
                if (avail <= 0.0 || remEc <= 0.0) continue;
                double take = System.Math.Min(avail, remEc);
                p.Resources["ElectricCharge"] = avail - take;
                remEc -= take;
            }
        }

        var preview = session.CareerScience.PreviewExperiment(
            def.Id, def.Title, def.BaseValue, def.MaxValue, def.TransmissionEfficiency,
            _currentBody, biome, sit, def.BiomeDependent, transmit);

        if (preview is null)
        {
            _hud.ShowBanner($"{def.Title} ({_currentBody.Name} - {biome} - {sit}) has no remaining Science!", 2.5);
            return;
        }

        if (!transmit)
        {
            if (_storedScienceReports.Any(r => string.Equals(r.Key, preview.Key, StringComparison.OrdinalIgnoreCase)))
            {
                _hud.ShowBanner("Experiment already stored on board! Recover vessel to claim 100% Science.", 3.0);
                return;
            }
            _storedScienceReports.Add(preview);
            _hasGatheredScienceOnCurrentBody = true;
            _contractCheckCooldown = 0.0;
            _hudScienceRefreshCooldown = 0.0;
            _hud.ShowBanner($"🧪 STORED ON BOARD: {preview.Title} ({preview.Biome}) +{preview.SciencePoints:F1} Sci (100% on Recovery)!", 4.0);
        }
        else
        {
            var committed = session.CareerScience.CommitReport(preview);
            if (committed is null)
            {
                _hud.ShowBanner($"{def.Title} already fully transmitted!", 2.5);
                return;
            }
            _transmittedScienceReports.Add(committed);
            double txSci = System.Math.Round(committed.SciencePoints * session.Strategies.TransmittedScienceMultiplier, 1);
            session.AwardCareerRewards(0.0, txSci, 0.5);
            _hasGatheredScienceOnCurrentBody = true;
            _contractCheckCooldown = 0.0;
            _hudScienceRefreshCooldown = 0.0;
            _hud.ShowBanner($"📡 TRANSMITTED: {committed.Title} ({committed.Biome}) +{txSci:F1} Sci ({def.TransmissionEfficiency * 100.0:F0}%)!", 4.5);
        }
    }

    private void RefreshHudSciencePanel(double altAsl, double altAgl)
    {
        var session = GameSession.Instance;
        var sit = ScienceLedger.ClassifySituation(_currentBody, altAsl, altAgl, _isLanded);
        string biome = ScienceLedger.ClassifyBiome(_currentBody, _vesselPosBodyRel, _ut);
        bool hasCrew = _vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0);
        bool hasAntenna = _vesselGraph.HasAntenna;
        bool canSurfaceSample = session.Facilities.CanTakeSurfaceSamples(session.Mode);

        var statuses = new List<ExperimentHudStatus>(session.ScienceExperiments.Count);
        foreach (var def in session.ScienceExperiments)
        {
            string shortTitle = def.Id switch
            {
                "crew_report" => "Crew Report",
                "eva_report" => "EVA Report",
                "mystery_goo" => "Mystery Goo",
                "temperature_scan" => "Thermometer",
                "barometer_scan" => "Barometer",
                "materials_study" => "SC-1 Materials",
                "surface_sample" => "Surface Sample",
                _ => def.Title
            };

            string? hint = null;
            if (!string.IsNullOrEmpty(def.RequiredPartId) && !_vesselGraph.HasPart(def.RequiredPartId))
                hint = "Not Fitted";
            else if (def.RequiresEva && !_isOnEva)
                hint = "Needs EVA";
            else if (def.RequiresCrew && !hasCrew)
                hint = "No Crew";
            else if (def.RequiresSurfaceSampleUnlock && !canSurfaceSample)
                hint = "R&D L2";
            else if (!def.Situations.Contains(sit.ToString(), StringComparer.OrdinalIgnoreCase))
                hint = "Wrong Alt";

            bool canKeep = false;
            bool canTx = false;
            double keepPts = 0.0;
            double txPts = 0.0;

            if (hint is null)
            {
                var keepPrev = session.CareerScience.PreviewExperiment(
                    def.Id, def.Title, def.BaseValue, def.MaxValue, def.TransmissionEfficiency,
                    _currentBody, biome, sit, def.BiomeDependent, transmit: false);
                if (keepPrev is not null && !_storedScienceReports.Any(r => string.Equals(r.Key, keepPrev.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    canKeep = true;
                    keepPts = keepPrev.SciencePoints;
                }
                else if (keepPrev is not null)
                {
                    hint = "Stored";
                }

                if (hasAntenna)
                {
                    var txPrev = session.CareerScience.PreviewExperiment(
                        def.Id, def.Title, def.BaseValue, def.MaxValue, def.TransmissionEfficiency,
                        _currentBody, biome, sit, def.BiomeDependent, transmit: true);
                    if (txPrev is not null)
                    {
                        canTx = true;
                        txPts = txPrev.SciencePoints;
                    }
                }

                if (!canKeep && !canTx && hint is null)
                    hint = "Done";
            }

            statuses.Add(new ExperimentHudStatus(def.Id, shortTitle, canKeep, canTx, keepPts, txPts, hint));
        }

        // [x] Science! Mod: Alert when entering a new Body/Biome/Situation with uncollected Science
        int readyNow = statuses.Count(s => s.CanKeep);
        string sitKey = $"{_currentBody.Id}:{biome}:{sit}";
        if (readyNow > 0 && sitKey != _lastScienceAlertKey)
        {
            _lastScienceAlertKey = sitKey;
            double totalReadyPts = statuses.Where(s => s.CanKeep).Sum(s => s.KeepPoints);
            if (_launched)
                _hud.ShowBanner($"🧪 [x] SCIENCE! {readyNow} New Experiment(s) Ready in {biome} ({sit}): +{totalReadyPts:F1} Sci!", 3.5);
        }

        double storedPts = _storedScienceReports.Sum(r => r.SciencePoints);
        _hud.UpdateSciencePanel(_currentBody.Name, biome, sit, _storedScienceReports.Count, storedPts, hasAntenna, statuses);
    }

    private void RunAllAvailableScience()
    {
        var session = GameSession.Instance;
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        var sit = ScienceLedger.ClassifySituation(_currentBody, altAsl, altAgl, _isLanded);
        string biome = ScienceLedger.ClassifyBiome(_currentBody, _vesselPosBodyRel, _ut);
        bool hasCrew = _vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0);
        bool canSurfaceSample = session.Facilities.CanTakeSurfaceSamples(session.Mode);

        int collected = 0;
        double totalPts = 0.0;

        foreach (var def in session.ScienceExperiments)
        {
            if (def.RequiresEva && !_isOnEva) continue;
            if (def.RequiresCrew && !hasCrew) continue;
            if (def.RequiresSurfaceSampleUnlock && !canSurfaceSample) continue;
            if (!string.IsNullOrEmpty(def.RequiredPartId) && !_vesselGraph.HasPart(def.RequiredPartId)) continue;
            if (!def.Situations.Contains(sit.ToString(), StringComparer.OrdinalIgnoreCase)) continue;

            var preview = session.CareerScience.PreviewExperiment(
                def.Id, def.Title, def.BaseValue, def.MaxValue, def.TransmissionEfficiency,
                _currentBody, biome, sit, def.BiomeDependent, transmit: false);
            if (preview is null) continue;
            if (_storedScienceReports.Any(r => string.Equals(r.Key, preview.Key, StringComparison.OrdinalIgnoreCase)))
                continue;

            _storedScienceReports.Add(preview);
            _hasGatheredScienceOnCurrentBody = true;
            collected++;
            totalPts += preview.SciencePoints;
        }

        if (collected > 0)
        {
            _contractCheckCooldown = 0.0;
            _hudScienceRefreshCooldown = 0.0;
            _audio.TriggerChatterBurst();
            _hud.ShowBanner($"🧪 [x] SCIENCE! Stored {collected} experiment(s) on board (+{totalPts:F1} Sci on Recovery)!", 4.0);
        }
        else
        {
            _hud.ShowBanner($"All available experiments in {biome} ({sit}) already stored!", 2.5);
        }
    }

    private void PerformQuickSave()
    {
        GameSession.Instance.QuickSave = new FlightQuickSave(
            _ut, _met, _currentBody.Id,
            _vesselPosBodyRel, _vesselVelBodyRel,
            _vesselNode.Quaternion.ToSim(),
            _vesselGraph.Clone(),
            _nextStageToFire,
            _maxAltitude);
        _hud.ShowBanner("QuickSave Saved (F5)", 2.0);
    }

    private void PerformQuickLoad()
    {
        var qs = GameSession.Instance.QuickSave;
        if (qs is null)
        {
            _hud.ShowBanner("No QuickSave available (Press F5 first)", 2.0);
            return;
        }

        ExitRailsWarp();
        _ut = qs.UniversalTime;
        _met = qs.MissionElapsedTime;
        _currentBody = _system.GetBody(qs.BodyId);
        _vesselGraph = qs.VesselSnapshot.Clone();
        _vesselNode.Initialize(_vesselGraph);

        _vesselPosBodyRel = qs.RelativePosition;
        _vesselVelBodyRel = qs.RelativeVelocity;
        _floatingOriginBodyRel = qs.RelativePosition;
        _vesselNode.Position = Vector3.Zero;
        _vesselNode.Quaternion = qs.Orientation.ToGodot();
        _vesselNode.LinearVelocity = qs.RelativeVelocity.ToGodot();
        _vesselNode.AngularVelocity = Vector3.Zero;

        _nextStageToFire = qs.NextStageToFire;
        _maxAltitude = qs.MaxAltitudeMeters;
        _planetRenderer.Initialize(_currentBody);
        _hudScienceRefreshCooldown = 0.0;
        _hud.ShowBanner("QuickSave Restored (F9)", 2.5);
    }

    private void RecoverVessel()
    {
        ExitRailsWarp();
        var session = GameSession.Instance;
        bool safe = _isLanded && _currentBody.IsHomeworld && _vesselGraph.PartCount > 0;

        var allMissionReports = new List<ScienceReport>(_transmittedScienceReports);
        double recoveredScienceFromReports = 0.0;
        double vesselFlightRecoverySci = 0.0;
        double refundFraction = 0.0;
        double fundsRefunded = 0.0;
        double repGained = 0.0;

        if (safe)
        {
            // Commit all 100% on-board stored experiments to the persistent R&D Science Archive
            foreach (var stored in _storedScienceReports)
            {
                var committed = session.CareerScience.CommitReport(stored);
                if (committed is not null)
                {
                    allMissionReports.Add(committed);
                    recoveredScienceFromReports += committed.SciencePoints;
                }
            }
            _storedScienceReports.Clear();

            // Award one-time Vessel Flight Recovery Science Bonus (Atmospheric / Suborbital / Orbital / Lunar)
            vesselFlightRecoverySci = session.CareerScience.AwardVesselRecoveryBonus(
                _maxAltitude, _achievedOrbitThisMission, _bodiesVisited);

            // Compute KSP distance-based part funds refund (98% near Space Center -> 50% far side) + Strategy Bonus!
            Vector3d curBodyFixed = _currentBody.RotateToBodyFixed(_vesselPosBodyRel, _ut);
            double distFromPad = Vector3d.Distance(curBodyFixed, _launchPadPosBodyFixed);
            double baseRefundFrac = ScienceLedger.ComputeRecoveryRefundFraction(distFromPad, _currentBody.RadiusMeters);
            refundFraction = System.Math.Clamp(baseRefundFrac * session.Strategies.RecoveryRefundMultiplier, 0.50, 0.98);
            fundsRefunded = session.Mode == GameMode.Career
                ? System.Math.Round(_vesselGraph.TotalCostFunds * refundFraction)
                : 0.0;

            repGained = _launched ? (2.0 + (_achievedOrbitThisMission ? 5.0 : 0.0)) : 0.0;
            session.AwardCareerRewards(fundsRefunded, recoveredScienceFromReports + vesselFlightRecoverySci, repGained);
            if (_launched && _vesselGraph.Parts.Any(p => p.Definition.CrewCapacity > 0))
            {
                var cmdr = session.CrewRoster.GetActiveCommander();
                cmdr.MissionsFlown++;
                cmdr.TotalFlightSeconds += _met;
                session.SaveCareerToDisk();
            }

            // Final contract check for Safe Recovery & Gather Science contracts
            _contractCheckCooldown = 0.0;
            UpdateCareerContracts(1.0);
        }

        double totalScienceThisMission = allMissionReports.Sum(r => r.SciencePoints) + vesselFlightRecoverySci;

        var summary = new MissionRecoverySummary(
            VesselName: _vesselGraph.Name,
            MissionElapsedSeconds: _met,
            MaxAltitudeMeters: _maxAltitude,
            BodiesVisited: _bodiesVisited.ToList(),
            ScienceReports: allMissionReports,
            VesselFlightRecoveryScience: vesselFlightRecoverySci,
            TotalScienceEarned: System.Math.Round(totalScienceThisMission, 1),
            VesselFundsRefunded: fundsRefunded,
            RecoveryRefundFraction: refundFraction,
            ReputationGained: repGained,
            LandedSafely: safe);

        session.LastMissionSummary = summary;
        _hud.ShowRecoverySummary(summary);
    }

    private void UpdateDebris(double dt)
    {
        Vector3d grav = _currentBody.GetGravityAcceleration(_vesselPosBodyRel);
        for (int i = _debrisVessels.Count - 1; i >= 0; i--)
        {
            var (node, life) = _debrisVessels[i];
            life -= dt;
            if (!IsInstanceValid(node) || life <= 0.0)
            {
                if (IsInstanceValid(node)) node.QueueFree();
                _debrisVessels.RemoveAt(i);
                continue;
            }
            node.ApplyCentralForce((grav * node.Mass).ToGodot());
            _debrisVessels[i] = (node, life);
        }
    }

    private void UpdateVisualsCameraAndHud(float dt)
    {
        var (bodyHelio, _) = _currentBody.GetHeliocentricStateAt(_ut);
        Vector3d sunDir = (-bodyHelio).Normalized;
        if (sunDir.LengthSquared < 0.5)
            sunDir = new Vector3d(0.7, 0.35, 0.6).Normalized;

        _sunLight.LookAtFromPosition(sunDir.ToGodot() * 100f, Vector3.Zero, Vector3.Up);

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        double pressureAtm = _currentBody.Atmosphere.GetPressureAtm(altAsl);
        float skyFactor = _currentBody.Atmosphere.HasAtmosphere
            ? Mathf.Clamp((float)System.Math.Pow(pressureAtm, 0.45), 0f, 1f)
            : 0f;
        var spaceCol = new Color(0.008f, 0.012f, 0.025f);
        var skyCol = SimMathBridge.ToColor(_currentBody.AtmosphereColorRgb) * 0.85f;
        _worldEnv.Environment.BackgroundColor = spaceCol.Lerp(skyCol, skyFactor);

        // PlanetShine mod: position subtle planetary albedo bounce light beneath the vessel
        Vector3 nadirDir = (-_vesselPosBodyRel.Normalized).ToGodot();
        _planetShineLight.Position = _vesselNode.Position + nadirDir * 16.0f;
        Color albedoCol = _currentBody.Atmosphere.HasAtmosphere
            ? SimMathBridge.ToColor(_currentBody.AtmosphereColorRgb)
            : SimMathBridge.ToColor(_currentBody.SurfaceColorRgb);
        _planetShineLight.LightColor = albedoCol;
        float altFade = Mathf.Clamp(1.0f - (float)(altAsl / (_currentBody.RadiusMeters * 0.85)), 0.05f, 1.0f);
        float daySide = Mathf.Clamp((float)(Vector3d.Dot(_vesselPosBodyRel.Normalized, sunDir) * 0.7 + 0.35), 0.05f, 1.0f);
        _planetShineLight.LightEnergy = 0.85f * altFade * daySide;

        _planetRenderer.UpdateForVessel(_vesselPosBodyRel, _floatingOriginBodyRel, _ut, sunDir);

        // Chase camera follows Astronaut during EVA or Spacecraft during flight
        if (!_mapMode)
        {
            Vector3 target = _isOnEva && _evaNode is not null ? _evaNode.Position : _vesselNode.Position;
            Vector3 up = (_isOnEva && _evaNode is not null ? _evaNode.PositionBodyRel : _vesselPosBodyRel).Normalized.ToGodot();
            Quaternion upBasis = new Quaternion(Vector3.Up, up);
            Vector3 offsetLocal = new(
                _camDist * MathF.Cos(_camPitch) * MathF.Sin(_camYaw),
                _camDist * MathF.Sin(_camPitch),
                _camDist * MathF.Cos(_camPitch) * MathF.Cos(_camYaw));
            _flightCamera.Position = target + upBasis * offsetLocal;
            _flightCamera.LookAt(target, up);
        }

        _patchRecomputeCooldown -= dt;
        if (_patchRecomputeCooldown <= 0.0)
        {
            _patchRecomputeCooldown = _mapMode ? 0.12 : 0.25;
            var maneuvers = _activeManeuver is not null ? new List<ManeuverNode> { _activeManeuver } : null;
            _cachedPatches = PatchedConics.PredictTrajectory(
                _system, _currentBody.Id, _vesselPosBodyRel, _vesselVelBodyRel, _ut, maneuvers, maxPatches: 4);
        }

        KeplerElements curOrbit = _cachedPatches.Count > 0
            ? _cachedPatches[0].Elements
            : OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);

        _mapView.UpdateMapState(_currentBody.Id, _vesselPosBodyRel, _vesselVelBodyRel, _ut, _activeManeuver, _cachedPatches);

        // Trajectories mod: predict atmospheric + rotating-body touchdown point when suborbital/descending
        _trajectoryPredictCooldown -= dt;
        if (_trajectoryPredictCooldown <= 0.0)
        {
            _trajectoryPredictCooldown = 0.45;
            double peAltCheck = curOrbit.PeriapsisAltitude(_currentBody.RadiusMeters);
            bool onImpactCourse = !_isLanded && (peAltCheck < (_currentBody.Atmosphere.HasAtmosphere ? _currentBody.Atmosphere.HeightMeters * 0.85 : 500.0));
            if (onImpactCourse)
            {
                _lastLandingPrediction = TrajectoryPredictor.PredictLanding(
                    _currentBody, _vesselPosBodyRel, _vesselVelBodyRel, _ut, _vesselGraph,
                    _currentBody.IsHomeworld ? _launchPadPosBodyFixed : null);
            }
            else
            {
                _lastLandingPrediction = null;
            }
        }
        _planetRenderer.UpdateLandingMarker(
            _lastLandingPrediction is { WillImpact: true },
            _lastLandingPrediction?.ImpactPositionBodyFixed ?? Vector3d.Zero,
            _ut,
            _floatingOriginBodyRel);
        _mapView.UpdateMapImpactMarker(_currentBody.Id, _lastLandingPrediction, _ut);

        // BetterBurnTime & Suicide Burn guidance
        _lastBurnGuidance = TrajectoryPredictor.ComputeBurnGuidance(
            _currentBody, _vesselPosBodyRel, _vesselVelBodyRel, altAgl, _isLanded, _vesselGraph, _activeManeuver, _ut);

        // Update 3D NavBall with orbital, maneuver, AND target station rendezvous markers
        var srfFrame = CelestialBody.GetLocalSurfaceFrame(_vesselPosBodyRel);
        Vector3d srfVel = _vesselVelBodyRel - _currentBody.GetRotatingFrameVelocity(_vesselPosBodyRel);
        Vector3d refVel = _orbitalSpeedMode ? _vesselVelBodyRel : srfVel;
        var orbFrame = OrbitSolver.ComputeOrbitalFrame(_vesselPosBodyRel, _vesselVelBodyRel.Length > 0.5 ? _vesselVelBodyRel : srfFrame.East);
        Vector3d prograde = refVel.Length > 0.5 ? refVel.Normalized : srfFrame.Up;
        Vector3d? manDir = _activeManeuver is not null
            ? _activeManeuver.GetInertialDeltaV(_vesselPosBodyRel, _vesselVelBodyRel).Normalized
            : null;

        _hud.NavBall.UpdateNavBall(
            _vesselNode.Quaternion.ToSim(),
            srfFrame,
            prograde,
            orbFrame.Normal,
            orbFrame.RadialOut,
            manDir,
            targetDirWorld: _lastRendezvous?.TargetDirectionWorld,
            targetRelProgradeWorld: _lastRendezvous?.RelativeProgradeWorld);

        double burnDur = _lastBurnGuidance.HasManeuverGuidance ? _lastBurnGuidance.ManeuverBurnDurationSeconds : 0.0;
        double verticalSpeed = Vector3d.Dot(srfVel, srfFrame.Up);
        double warpFactor = _onRails
            ? RailWarpLevels[System.Math.Clamp(_warpIndex, 0, RailWarpLevels.Length - 1)]
            : PhysicsWarpLevels[System.Math.Clamp(_warpIndex, 0, PhysicsWarpLevels.Length - 1)];

        // Authentic KSP: Allow Recovery whenever safely landed on Homeworld (including LaunchPad science hops!)
        bool canRecover = _isLanded && _currentBody.IsHomeworld && !_isOnEva;

        var session = GameSession.Instance;
        _hudScienceRefreshCooldown -= dt;
        if (_hudScienceRefreshCooldown <= 0.0)
        {
            _hudScienceRefreshCooldown = 0.25;
            RefreshHudSciencePanel(altAsl, altAgl);
        }

        _hud.UpdateModGuidance(
            autopilotMode: _flightComputer.Mode,
            autopilotStatus: string.IsNullOrEmpty(_lastAutopilotOut.StatusText) ? "Flight Computer: Standby" : _lastAutopilotOut.StatusText,
            burnGuidance: _lastBurnGuidance,
            landingPrediction: _lastLandingPrediction,
            chattererEnabled: _audio.ChattererEnabled,
            rendezvous: _lastRendezvous,
            vesselOrientation: _vesselNode.Quaternion.ToSim(),
            activeAlarmCount: session.Alarms.Alarms.Count);

        _hud.UpdateTelemetry(
            bodyName: _currentBody.Name,
            altitudeDisplay: _showAgl ? altAgl : altAsl,
            showAgl: _showAgl,
            verticalSpeed: verticalSpeed,
            speedDisplay: refVel.Length,
            orbitalSpeedMode: _orbitalSpeedMode,
            metSeconds: _met,
            warpFactor: warpFactor,
            onRails: _onRails,
            pressureAtm: pressureAtm,
            throttle: _throttle,
            gLoad: _lastGLoad,
            maxThermalFrac: _lastThermalFrac,
            dynamicPressurePa: _lastDynamicPressure,
            orbit: curOrbit,
            bodyRadius: _currentBody.RadiusMeters,
            nextStage: _nextStageToFire,
            vessel: _vesselGraph,
            sasMode: _sas.Mode,
            rcsEnabled: _rcsEnabled,
            isOnEva: _isOnEva,
            evaPropellant: _evaNode?.EvaPropellant ?? EvaController.MaxEvaPropellant,
            audioMuted: _audio.Muted,
            rendezvous: _lastRendezvous,
            activeContracts: session.Contracts.ActiveContracts,
            gameMode: session.Mode,
            funds: session.Funds,
            spendableScience: session.SpendableScience,
            reputation: session.Reputation,
            activeManeuver: _activeManeuver,
            currentUt: _ut,
            burnDuration: burnDur,
            canRecover: canRecover,
            mapModeActive: _mapMode);
    }
}
