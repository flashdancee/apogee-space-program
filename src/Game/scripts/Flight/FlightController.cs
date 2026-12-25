using Apogee.Game.Autoload;
using Apogee.Game.Bridge;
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
/// Authoritative Flight Scene Controller coordinating:
/// - 64-bit SoI-relative spacecraft state + 500 m Floating Origin recentering (Zero Kraken)
/// - Compound Jolt RigidBody3D active vessel + independently simulated decoupled booster debris
/// - Inverse-square spherical gravity, rotating atmosphere drag/fin lift/parachutes/reentry heat
/// - 3-axis inertia-aware PID SAS & engine thrust-vectoring gimbal
/// - Seamless On-Rails Analytical Time Warp (1x -> 100,000x) and SoI transitions (Aurelia <-> Selene <-> Mintaka <-> Solis)
/// - Seamless Flight View <-> 3D Map View toggle (M) with Patched Conics & 6-axis Maneuver Nodes
/// - Science experiments, QuickSave/QuickLoad (F5/F9), and Mission Recovery Summary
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
    private readonly SasController _sas = new();
    private readonly ScienceLedger _missionScience = new();
    private readonly HashSet<string> _bodiesVisited = new(StringComparer.OrdinalIgnoreCase);

    // 64-bit authoritative state in _currentBody's inertial frame
    private double _ut;
    private double _met;
    private bool _launched;
    private bool _isLanded = true;
    private Vector3d _floatingOriginBodyRel;
    private Vector3d _vesselPosBodyRel;
    private Vector3d _vesselVelBodyRel;

    // On-rails analytical orbit (used when _onRails == true)
    private bool _onRails;
    private KeplerElements _railsOrbit;
    private int _warpIndex;
    private double _warpTargetUt = double.NaN;

    // Flight control & UI state
    private double _throttle;
    private int _nextStageToFire;
    private bool _landingLegsDeployed;
    private bool _orbitalSpeedMode;
    private bool _showAgl = true;
    private bool _mapMode;
    private double _maxAltitude;
    private double _lastGLoad = 1.0;
    private double _lastDynamicPressure;
    private double _lastThermalFrac;

    private ManeuverNode? _activeManeuver;
    private List<ConicPatch> _cachedPatches = [];
    private double _patchRecomputeCooldown;

    // Decoupled stage debris tracked in floating-origin local space
    private readonly List<(VesselNode3D Node, double Lifetime)> _debrisVessels = [];

    // Lighting, sky & camera
    private WorldEnvironment _worldEnv = null!;
    private DirectionalLight3D _sunLight = null!;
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

        SetupEnvironmentAndCamera();
        SetupPlanetAndMap();
        SpawnVesselOnLaunchpad();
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

        _flightCamera = new Camera3D { Fov = 58.0f, Near = 0.25f, Far = 60_000.0f, Current = true };
        AddChild(_flightCamera);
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

    private void SpawnVesselOnLaunchpad()
    {
        _vesselNode = new VesselNode3D { Name = "ActiveVessel" };
        AddChild(_vesselNode);
        _vesselNode.Initialize(_vesselGraph);

        var massProps = _vesselNode.MassProps;
        double padElevation = _currentBody.RadiusMeters + 12.0; // Launchpad plateau at 12 m ASL
        double rocketBottomClearance = -massProps.LowestPointLocalY + 0.15;

        // Place upright on Aurelia's equatorial launchpad at +X (body-fixed)
        Vector3d padDir = _currentBody.RotateToInertial(Vector3d.UnitX, _ut).Normalized;
        _vesselPosBodyRel = padDir * (padElevation + rocketBottomClearance);
        _vesselVelBodyRel = _currentBody.GetRotatingFrameVelocity(_vesselPosBodyRel);
        _floatingOriginBodyRel = _vesselPosBodyRel;

        Quaterniond uprightQuat = Quaterniond.FromToRotation(Vector3d.UnitY, padDir);
        _vesselNode.Position = Vector3.Zero;
        _vesselNode.Quaternion = uprightQuat.ToGodot();
        _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
        _vesselNode.AngularVelocity = Vector3.Zero;

        _sas.SetMode(SasMode.StabilityAssist, uprightQuat);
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
        _hud.OnWarpDelta += AdjustWarp;
        _hud.OnWarpToSpecial += StartWarpToSpecial;
        _hud.OnCollectScience += CollectScienceExperiment;
        _hud.OnQuickSave += PerformQuickSave;
        _hud.OnQuickLoad += PerformQuickLoad;
        _hud.OnRecoverVessel += RecoverVessel;
        _hud.OnRevertToVab += () => GameSession.Instance.GoToVab();
        _hud.OnToggleLegs += () =>
        {
            _landingLegsDeployed = !_landingLegsDeployed;
            _hud.ShowBanner(_landingLegsDeployed ? "Landing Legs DEPLOYED" : "Landing Legs RETRACTED", 2.0);
        };
        _hud.OnToggleVelocityMode += () => _orbitalSpeedMode = !_orbitalSpeedMode;
        _hud.OnToggleAltitudeMode += () => _showAgl = !_showAgl;

        _hud.ShowBanner($"{_vesselGraph.Name} ready on Aurelia Pad — Press Z (full throttle) + SPACE (stage)!", 5.0);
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
                _camDist = Mathf.Clamp(_camDist * 0.88f, 4.0f, 160.0f);
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
                _camDist = Mathf.Clamp(_camDist * 1.14f, 4.0f, 160.0f);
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
                case Key.Space: FireNextStage(); break;
                case Key.Z: _throttle = 1.0; break;
                case Key.X: _throttle = 0.0; break;
                case Key.T:
                    _sas.SetEnabled(!_sas.Enabled, _vesselNode.Quaternion.ToSim());
                    _hud.ShowBanner(_sas.Enabled ? $"SAS ON ({_sas.Mode})" : "SAS OFF", 1.8);
                    break;
                case Key.G:
                    _landingLegsDeployed = !_landingLegsDeployed;
                    _hud.ShowBanner(_landingLegsDeployed ? "Landing Legs DEPLOYED" : "Landing Legs RETRACTED", 2.0);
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
        // Continuous throttle input
        if (Input.IsKeyPressed(Key.Shift))
            _throttle = System.Math.Clamp(_throttle + delta * 0.65, 0.0, 1.0);
        if (Input.IsKeyPressed(Key.Ctrl))
            _throttle = System.Math.Clamp(_throttle - delta * 0.65, 0.0, 1.0);

        // Pilot attitude input (local X=pitch, Y=roll, Z=yaw)
        double pitchIn = (Input.IsKeyPressed(Key.W) ? -1.0 : 0.0) + (Input.IsKeyPressed(Key.S) ? 1.0 : 0.0);
        double yawIn = (Input.IsKeyPressed(Key.D) ? -1.0 : 0.0) + (Input.IsKeyPressed(Key.A) ? 1.0 : 0.0);
        double rollIn = (Input.IsKeyPressed(Key.Q) ? 1.0 : 0.0) + (Input.IsKeyPressed(Key.E) ? -1.0 : 0.0);
        Vector3d pilotInput = new(pitchIn, rollIn, yawIn);

        double simDt = delta;
        if (_onRails)
        {
            StepOnRailsWarp(delta);
        }
        else
        {
            double physWarp = PhysicsWarpLevels[System.Math.Clamp(_warpIndex, 0, PhysicsWarpLevels.Length - 1)];
            simDt = delta * physWarp;
            StepOffRailsPhysics(simDt, pilotInput);
        }

        _ut += simDt;
        if (_launched)
            _met += simDt;

        UpdateSoITransitions();
        UpdateDebris(delta);
        UpdateVisualsCameraAndHud((float)delta);
    }

    private void StepOnRailsWarp(double realDelta)
    {
        double warp = RailWarpLevels[System.Math.Clamp(_warpIndex, 0, RailWarpLevels.Length - 1)];
        double dt = realDelta * warp;

        // Auto-stop warp when approaching target UT (Ap/Pe/Maneuver Node)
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

        // Auto-exit rails warp if diving into atmosphere or dangerously close to terrain
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(pos);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(pos, nextUt);
        if ((_currentBody.Atmosphere.HasAtmosphere && altAsl < _currentBody.Atmosphere.HeightMeters) || altAgl < 4_000.0)
        {
            ExitRailsWarp();
            _hud.ShowBanner("Atmospheric / Low-Altitude Entry — Returning to 1x Physics", 3.0);
        }
    }

    private void StepOffRailsPhysics(double dt, Vector3d pilotInput)
    {
        // Sync 64-bit authoritative state from Jolt RigidBody3D local offset
        _vesselPosBodyRel = _floatingOriginBodyRel + _vesselNode.Position.ToSim();
        _vesselVelBodyRel = _vesselNode.LinearVelocity.ToSim();

        // Floating Origin shift whenever vessel moves > 500 m from local origin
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
        }

        _vesselNode.SyncMassProperties();
        var massProps = _vesselNode.MassProps;
        Quaterniond ori = _vesselNode.Quaternion.ToSim().Normalized;

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        _maxAltitude = System.Math.Max(_maxAltitude, altAsl);

        // Auto-switch speed display to Orbital above 35 km (classic KSP QOL!)
        if (_currentBody.IsHomeworld && altAsl > 35_000.0 && !_orbitalSpeedMode)
            _orbitalSpeedMode = true;

        double pressureAtm = _currentBody.Atmosphere.GetPressureAtm(altAsl);
        Vector3d gravityAccel = _currentBody.GetGravityAcceleration(_vesselPosBodyRel);
        Vector3d gravityForce = gravityAccel * massProps.TotalMassKg;

        // 1. Solar power trickle recharge
        double solarGen = _vesselGraph.Parts.Sum(p => p.Definition.SolarPowerPerSec) * dt;
        if (solarGen > 0.0)
        {
            foreach (var p in _vesselGraph.Parts.Where(p => p.GetMaxResource("ElectricCharge") > 0))
            {
                double maxEc = p.GetMaxResource("ElectricCharge");
                p.Resources["ElectricCharge"] = System.Math.Min(maxEc, p.GetResource("ElectricCharge") + solarGen);
            }
        }

        // 2. Engine thrust + fuel consumption + thrust-vectoring gimbal authority
        Vector3d totalThrustWorld = Vector3d.Zero;
        double activeGimbalTorqueNm = 0.0;
        Vector3d noseDirWorld = ori.Rotate(Vector3d.UnitY).Normalized;

        foreach (var part in _vesselGraph.Parts)
        {
            part.CurrentThrottleFraction = 0.0;
            if (!part.IsEngineActive || part.Definition.Engine is not { } eng)
                continue;

            if (_vesselGraph.TryConsumeEnginePropellant(part, _throttle, dt, out double frac))
            {
                part.CurrentThrottleFraction = frac;
                double thrustN = eng.GetThrustNewtonsAtPressure(pressureAtm) * frac;
                totalThrustWorld += noseDirWorld * thrustN;

                if (eng.GimbalRangeDeg > 0.0)
                {
                    double leverArm = System.Math.Max(1.0, (part.LocalPosition - massProps.CenterOfMassLocal).Length);
                    activeGimbalTorqueNm += thrustN * System.Math.Sin(eng.GimbalRangeDeg * AstroConstants.DegToRad) * leverArm;
                }
            }
        }

        if (totalThrustWorld.LengthSquared > 100.0)
            _launched = true;

        // 3. Aerodynamic drag, fin stability torque, parachute canopy, and convective reentry heat
        Vector3d surfaceVel = _currentBody.GetRotatingFrameVelocity(_vesselPosBodyRel);
        Vector3d airRelVel = _vesselVelBodyRel - surfaceVel;
        var aero = AeroThermalModel.Step(
            _vesselGraph,
            massProps,
            _currentBody.Atmosphere,
            altAsl,
            altAgl,
            airRelVel,
            ori,
            dt);

        _lastDynamicPressure = aero.DynamicPressurePa;
        _lastThermalFrac = aero.MaxThermalFraction;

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

        // 4. SAS PID Attitude Controller (Reaction Wheels + Gimbal Torque)
        Vector3d? sasTargetDir = ResolveSasTargetDirection(_vesselPosBodyRel, _vesselVelBodyRel, airRelVel);
        double totalControlTorqueNm = massProps.TotalReactionWheelTorqueNm + activeGimbalTorqueNm;
        Vector3d ctrlCmd = _sas.ComputeTorqueCommand(
            ori,
            _vesselNode.AngularVelocity.ToSim(),
            pilotInput,
            sasTargetDir,
            massProps.InertiaTensorLocal.Diagonal,
            totalControlTorqueNm);

        Vector3d controlTorqueLocal = ctrlCmd * totalControlTorqueNm;
        Vector3d controlTorqueWorld = ori.Rotate(controlTorqueLocal);

        // 5. Terrain Contact / Landing Legs / Launchpad Support (Exact SimCore terrain parity!)
        double lowestPartClearance = -massProps.LowestPointLocalY + (_landingLegsDeployed ? 0.45 : 0.12);
        Vector3d surfaceNormal = _vesselPosBodyRel.Normalized;
        double terrainRadius = _currentBody.GetSurfaceRadiusAt(_currentBody.RotateToBodyFixed(surfaceNormal, _ut));
        double currentRadius = _vesselPosBodyRel.Length;
        double penetration = (terrainRadius + lowestPartClearance) - currentRadius;

        Vector3d nonGravForce = totalThrustWorld + aero.NetForceWorld;
        _lastGLoad = StructuralStressModel.Evaluate(nonGravForce / massProps.TotalMassKg, aero.DynamicPressurePa).GLoad;

        if (penetration >= 0.0)
        {
            double radialSpeed = Vector3d.Dot(airRelVel, surfaceNormal);
            double outwardThrustAccel = Vector3d.Dot(totalThrustWorld, surfaceNormal) / massProps.TotalMassKg;
            double gravMag = gravityAccel.Length;

            if (outwardThrustAccel > gravMag * 1.02 && radialSpeed >= -0.5)
            {
                // Clean liftoff!
                _isLanded = false;
                _vesselNode.ApplyCentralForce((gravityForce + nonGravForce).ToGodot());
                _vesselNode.ApplyTorque((controlTorqueWorld + aero.NetTorqueWorld).ToGodot());
            }
            else
            {
                // Touchdown / resting on pad or lunar surface
                if (!_isLanded && System.Math.Abs(radialSpeed) > 16.0)
                {
                    _hud.ShowBanner($"HARD IMPACT ({System.Math.Abs(radialSpeed):F1} m/s)! Check descent rate / parachutes!", 4.5);
                }

                _isLanded = true;
                // Snap cleanly onto surface without jitter or Kraken bounce
                Vector3d clampedPos = surfaceNormal * (terrainRadius + lowestPartClearance);
                _vesselNode.Position = (clampedPos - _floatingOriginBodyRel).ToGodot();

                // Damp relative surface velocity smoothly so vessel rests stably on terrain/pad
                Vector3d dampedVel = surfaceVel + airRelVel * System.Math.Max(0.0, 1.0 - dt * 8.0);
                // Remove any inward velocity into ground
                double vIn = Vector3d.Dot(dampedVel - surfaceVel, surfaceNormal);
                if (vIn < 0.0)
                    dampedVel -= surfaceNormal * vIn;

                _vesselNode.LinearVelocity = dampedVel.ToGodot();
                _vesselNode.AngularVelocity = _vesselNode.AngularVelocity * (float)System.Math.Max(0.0, 1.0 - dt * 8.0);
                _lastGLoad = gravMag / AstroConstants.StandardGravity;
            }
        }
        else
        {
            _isLanded = false;
            _vesselNode.ApplyCentralForce((gravityForce + nonGravForce).ToGodot());
            _vesselNode.ApplyTorque((controlTorqueWorld + aero.NetTorqueWorld).ToGodot());
        }

        _vesselNode.UpdatePartVisuals(pressureAtm, ctrlCmd, _landingLegsDeployed, (float)dt);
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
        // 1. Check entry into a child body's Sphere of Influence (e.g., Aurelia -> Selene or Mintaka)
        foreach (var child in _currentBody.Children)
        {
            var (cPos, cVel) = child.GetRelativeStateAt(_ut);
            double dist = Vector3d.Distance(_vesselPosBodyRel, cPos);
            if (dist < child.SphereOfInfluenceRadius * 0.995)
            {
                _currentBody = child;
                _bodiesVisited.Add(child.Name);
                _vesselPosBodyRel -= cPos;
                _vesselVelBodyRel -= cVel;
                _floatingOriginBodyRel = _vesselPosBodyRel;
                _vesselNode.Position = Vector3.Zero;
                _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
                _planetRenderer.Initialize(_currentBody);
                if (_onRails)
                    _railsOrbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
                _patchRecomputeCooldown = 0.0;
                _hud.ShowBanner($"Entered Sphere of Influence: {_currentBody.Name}!", 4.5);
                return;
            }
        }

        // 2. Check escape to parent body's Sphere of Influence
        if (_currentBody.Parent is not null &&
            double.IsFinite(_currentBody.SphereOfInfluenceRadius) &&
            _vesselPosBodyRel.Length > _currentBody.SphereOfInfluenceRadius * 1.005)
        {
            var (bPos, bVel) = _currentBody.GetRelativeStateAt(_ut);
            _currentBody = _currentBody.Parent;
            _bodiesVisited.Add(_currentBody.Name);
            _vesselPosBodyRel = bPos + _vesselPosBodyRel;
            _vesselVelBodyRel = bVel + _vesselVelBodyRel;
            _floatingOriginBodyRel = _vesselPosBodyRel;
            _vesselNode.Position = Vector3.Zero;
            _vesselNode.LinearVelocity = _vesselVelBodyRel.ToGodot();
            _planetRenderer.Initialize(_currentBody);
            if (_onRails)
                _railsOrbit = OrbitSolver.FromStateVectors(_vesselPosBodyRel, _vesselVelBodyRel, _currentBody.GravitationalParameter, _ut);
            _patchRecomputeCooldown = 0.0;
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

        var detached = _vesselGraph.ActivateStage(stage);
        if (detached.Count > 0)
        {
            Quaterniond ori = _vesselNode.Quaternion.ToSim();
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
            }
            _vesselNode.RebuildCompoundBody();
        }

        _hud.ShowBanner($"Stage {stage} Activated!", 2.0);
    }

    private void AdjustWarp(int deltaIndex)
    {
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        bool inSpace = !_currentBody.Atmosphere.HasAtmosphere || altAsl >= _currentBody.Atmosphere.HeightMeters;

        if (!inSpace || _isLanded)
        {
            // Physics warp (1x-4x) inside atmosphere
            _onRails = false;
            _warpIndex = System.Math.Clamp(_warpIndex + deltaIndex, 0, PhysicsWarpLevels.Length - 1);
            return;
        }

        if (!_onRails && deltaIndex > 0)
        {
            // Enter On-Rails Analytical Time Warp!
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

    private void CollectScienceExperiment(string expId)
    {
        var def = GameSession.Instance.ScienceExperiments.FirstOrDefault(e => e.Id == expId);
        if (def is null) return;

        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        var sit = ScienceLedger.ClassifySituation(_currentBody, altAsl, altAgl, _isLanded);

        if (!def.Situations.Contains(sit.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            _hud.ShowBanner($"{def.Title} cannot be run in situation: {sit}", 2.5);
            return;
        }

        var report = _missionScience.CollectExperiment(def.Id, def.Title, def.BaseValue, _currentBody, sit, _vesselGraph, def.RequiresScienceBay);
        if (report is null)
        {
            _hud.ShowBanner(def.RequiresScienceBay && !_vesselGraph.HasScienceBay
                ? "Requires SC-1 Science Bay part!"
                : $"{def.Title} ({_currentBody.Name} - {sit}) already collected!", 2.5);
            return;
        }

        // Also record in Career Science
        GameSession.Instance.CareerScience.CollectExperiment(def.Id, def.Title, def.BaseValue, _currentBody, sit, _vesselGraph, def.RequiresScienceBay);
        _hud.ShowBanner($"SCIENCE: {report.Title} ({report.BodyName} {report.Situation}) +{report.SciencePoints:F1} pts!", 4.0);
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
        _hud.ShowBanner("QuickSave Restored (F9)", 2.5);
    }

    private void RecoverVessel()
    {
        ExitRailsWarp();
        var summary = new MissionRecoverySummary(
            VesselName: _vesselGraph.Name,
            MissionElapsedSeconds: _met,
            MaxAltitudeMeters: _maxAltitude,
            BodiesVisited: _bodiesVisited.ToList(),
            ScienceReports: _missionScience.Reports.ToList(),
            TotalScienceEarned: _missionScience.TotalScience,
            LandedSafely: _isLanded && _currentBody.IsHomeworld && _vesselGraph.PartCount > 0);
        GameSession.Instance.LastMissionSummary = summary;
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
        // Sun direction from heliocentric coordinates
        var (bodyHelio, _) = _currentBody.GetHeliocentricStateAt(_ut);
        Vector3d sunDir = (-bodyHelio).Normalized;
        if (sunDir.LengthSquared < 0.5)
            sunDir = new Vector3d(0.7, 0.35, 0.6).Normalized;

        _sunLight.LookAtFromPosition(sunDir.ToGodot() * 100f, Vector3.Zero, Vector3.Up);

        // Smooth sky color fade from Aurelia daytime blue to pitch-black space by 45 km
        double altAsl = _currentBody.GetAltitudeAboveSeaLevel(_vesselPosBodyRel);
        double altAgl = _currentBody.GetAltitudeAboveTerrain(_vesselPosBodyRel, _ut);
        double pressureAtm = _currentBody.Atmosphere.GetPressureAtm(altAsl);
        float skyFactor = _currentBody.Atmosphere.HasAtmosphere
            ? Mathf.Clamp((float)System.Math.Pow(pressureAtm, 0.45), 0f, 1f)
            : 0f;
        var spaceCol = new Color(0.008f, 0.012f, 0.025f);
        var skyCol = SimMathBridge.ToColor(_currentBody.AtmosphereColorRgb) * 0.85f;
        _worldEnv.Environment.BackgroundColor = spaceCol.Lerp(skyCol, skyFactor);

        // Update planetary terrain & launchpad
        _planetRenderer.UpdateForVessel(_vesselPosBodyRel, _floatingOriginBodyRel, _ut, sunDir);

        // Update flight chase camera aligned with local surface Up
        if (!_mapMode)
        {
            Vector3 up = _vesselPosBodyRel.Normalized.ToGodot();
            Vector3 target = _vesselNode.Position;
            Quaternion upBasis = new Quaternion(Vector3.Up, up);
            Vector3 offsetLocal = new(
                _camDist * MathF.Cos(_camPitch) * MathF.Sin(_camYaw),
                _camDist * MathF.Sin(_camPitch),
                _camDist * MathF.Cos(_camPitch) * MathF.Cos(_camYaw));
            _flightCamera.Position = target + upBasis * offsetLocal;
            _flightCamera.LookAt(target, up);
        }

        // Recompute Patched Conics at ~6 Hz (or immediately on maneuver/SoI changes)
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

        // Update 3D Map View
        _mapView.UpdateMapState(_currentBody.Id, _vesselPosBodyRel, _vesselVelBodyRel, _ut, _activeManeuver, _cachedPatches);

        // Update 3D NavBall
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
            manDir);

        // Estimate active maneuver burn duration from current active/available thrust
        double burnDur = 0.0;
        if (_activeManeuver is not null)
        {
            var eng = _vesselGraph.Parts.FirstOrDefault(p => p.IsEngineActive && p.Definition.Engine is not null)
                   ?? _vesselGraph.Parts.FirstOrDefault(p => p.Definition.Engine is not null);
            if (eng?.Definition.Engine is { } eSpec)
            {
                burnDur = _activeManeuver.EstimateBurnDurationSeconds(
                    _vesselNode.MassProps.TotalMassKg,
                    eSpec.MaxThrustVacuumKN * 1000.0,
                    eSpec.IspVacuum);
            }
        }

        double verticalSpeed = Vector3d.Dot(srfVel, srfFrame.Up);
        double warpFactor = _onRails
            ? RailWarpLevels[System.Math.Clamp(_warpIndex, 0, RailWarpLevels.Length - 1)]
            : PhysicsWarpLevels[System.Math.Clamp(_warpIndex, 0, PhysicsWarpLevels.Length - 1)];

        bool canRecover = _isLanded && _currentBody.IsHomeworld && _launched;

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
            activeManeuver: _activeManeuver,
            currentUt: _ut,
            burnDuration: burnDur,
            canRecover: canRecover,
            mapModeActive: _mapMode);
    }
}
