using Apogee.SimCore.Math;

namespace Apogee.SimCore.Vessel;

/// <summary>
/// Builds verified, balanced starter spacecraft presets (Hopper, Orbiter-1, Lunar Lander)
/// using the PartRegistry so players can launch immediately or customize them in the VAB.
/// </summary>
public static class StarterCraftFactory
{
    /// <summary>
    /// Genuine Day-1 Career Mode rocket built strictly from Tier-0 Start Node parts:
    /// Mk1 Command Pod + Mk1 Parachute + Mystery Goo + RT-5 Flea SRB + 3 Fins (~2.7t, easily clears 1,000m-5,000m!).
    /// </summary>
    public static VesselGraph CreateFleaStarter(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "Flea-1 Sounding Starter" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(pod);

        g.AttachStackAbove(pod, reg.Get("chute_mk1"), stageIndex: 0);
        if (reg.TryGet("sci_goo", out var gooDef))
            g.AttachRadialSymmetry(pod, gooDef, symmetryCount: 2, verticalOffsetMeters: -0.1, stageIndex: 0);

        var fleaDef = reg.TryGet("srb_flea", out var f) ? f : reg.Get("srb_hammer");
        var srb = g.AttachStackBelow(pod, fleaDef, stageIndex: 1);
        g.AttachRadialSymmetry(srb, reg.Get("fin_stabilizer"), symmetryCount: 3, verticalOffsetMeters: -0.45, stageIndex: 1);

        return g;
    }

    /// <summary>
    /// Simple suborbital sounding rocket (~1,700 m/s Delta-V) for first launches and parachute recovery.
    /// </summary>
    public static VesselGraph CreateHopper(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "Apogee Hopper Mk1" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(pod);

        g.AttachStackAbove(pod, reg.Get("chute_mk1"), stageIndex: 0);
        var shield = g.AttachStackBelow(pod, reg.Get("heatshield_125"), stageIndex: 0);
        var dec = g.AttachStackBelow(shield, reg.Get("decoupler_stack_125"), stageIndex: 1);
        var srb = g.AttachStackBelow(dec, reg.Get("srb_hammer"), stageIndex: 2);
        g.AttachRadialSymmetry(srb, reg.Get("fin_stabilizer"), symmetryCount: 3, verticalOffsetMeters: -1.1, stageIndex: 2);

        return g;
    }

    /// <summary>
    /// Two-stage liquid orbital launcher (~4,300 m/s vacuum Delta-V) capable of reaching 100 km Aurelia orbit and returning safely.
    /// </summary>
    public static VesselGraph CreateOrbiter1(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "Orbiter-1" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(pod);

        g.AttachStackAbove(pod, reg.Get("chute_mk1"), stageIndex: 0);
        var sci = g.AttachStackBelow(pod, reg.Get("science_bay"), stageIndex: 0);
        var shield = g.AttachStackBelow(sci, reg.Get("heatshield_125"), stageIndex: 0);

        // Upper Orbital Stage (Stage 2: decouple lower & ignite Vesper; Stage 1: decouple pod for reentry)
        var decPod = g.AttachStackBelow(shield, reg.Get("decoupler_stack_125"), stageIndex: 1);
        var tankUpper = g.AttachStackBelow(decPod, reg.Get("tank_fl400"), stageIndex: 2);
        g.AttachRadialSymmetry(tankUpper, reg.Get("solar_panel"), symmetryCount: 2, verticalOffsetMeters: 0.2, stageIndex: 2);
        var engUpper = g.AttachStackBelow(tankUpper, reg.Get("engine_terrier"), stageIndex: 2);

        // First Ascent Stage (Stage 3: ignite Kestrel + 2 radial Anvil SRBs)
        var decMain = g.AttachStackBelow(engUpper, reg.Get("decoupler_stack_125"), stageIndex: 2);
        var tankCore1 = g.AttachStackBelow(decMain, reg.Get("tank_fl800"), stageIndex: 3);
        var tankCore2 = g.AttachStackBelow(tankCore1, reg.Get("tank_fl400"), stageIndex: 3);
        g.AttachStackBelow(tankCore2, reg.Get("engine_swivel"), stageIndex: 3);
        g.AttachRadialSymmetry(tankCore2, reg.Get("fin_stabilizer"), symmetryCount: 4, verticalOffsetMeters: -0.45, stageIndex: 3);

        // Pair of strap-on radial boosters with nose cones (Stage 4: liftoff; Stage 3: jettison SRBs? Keep Stage 3 liftoff, Stage 2 decouple!)
        var radDecs = g.AttachRadialSymmetry(tankCore1, reg.Get("decoupler_radial"), symmetryCount: 2, verticalOffsetMeters: -0.8, stageIndex: 3);
        foreach (var rd in radDecs)
        {
            Vector3d outDir = new Vector3d(rd.LocalPosition.X, 0.0, rd.LocalPosition.Z).Normalized;
            var srbDef = reg.Get("srb_hammer");
            var srb = new PartInstance(srbDef)
            {
                ParentInstanceId = rd.InstanceId,
                AttachmentMode = AttachmentMode.Radial,
                LocalPosition = rd.LocalPosition + outDir * (rd.Definition.RadiusMeters + srbDef.RadiusMeters * 0.9),
                LocalRotation = rd.LocalRotation,
                StageIndex = 4
            };
            g.AddPart(srb);
            g.AttachStackAbove(srb, reg.Get("nosecone_aero"), stageIndex: 4);
        }

        // Core engine also ignites on Stage 4 for strong liftoff TWR
        foreach (var p in g.Parts.Where(p => p.PartId == "engine_swivel"))
            p.StageIndex = 4;

        return g;
    }

    /// <summary>
    /// Three-stage lunar spacecraft (~6,300+ m/s vacuum Delta-V) engineered for Aurelia launch -> Selene landing -> safe return.
    /// </summary>
    public static VesselGraph CreateLunarLander(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "Selene Explorer III" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(pod);

        g.AttachStackAbove(pod, reg.Get("chute_mk1"), stageIndex: 0);
        var sci = g.AttachStackBelow(pod, reg.Get("science_bay"), stageIndex: 0);
        var shield = g.AttachStackBelow(sci, reg.Get("heatshield_125"), stageIndex: 0);

        // Stage 1: Jettison lander propulsion prior to Aurelia reentry
        var decLander = g.AttachStackBelow(shield, reg.Get("decoupler_stack_125"), stageIndex: 1);

        // Stage 2: Lunar Descent & Return Stage (Vesper engine + 3t propellant + 4 landing legs + solar)
        var tankLander = g.AttachStackBelow(decLander, reg.Get("tank_fl400"), stageIndex: 2);
        var tankLanderTrim = g.AttachStackBelow(tankLander, reg.Get("tank_fl100"), stageIndex: 2);
        g.AttachRadialSymmetry(tankLanderTrim, reg.Get("leg_lander"), symmetryCount: 4, verticalOffsetMeters: -0.35, stageIndex: 2);
        g.AttachRadialSymmetry(tankLander, reg.Get("solar_panel"), symmetryCount: 2, verticalOffsetMeters: 0.3, stageIndex: 2);
        var engLander = g.AttachStackBelow(tankLanderTrim, reg.Get("engine_terrier"), stageIndex: 2);

        // Stage 3: Trans-Lunar Injection & Orbital Insertion Stage (Kestrel + 6t propellant)
        var decTli = g.AttachStackBelow(engLander, reg.Get("decoupler_stack_125"), stageIndex: 2);
        var tankTli1 = g.AttachStackBelow(decTli, reg.Get("tank_fl800"), stageIndex: 3);
        var tankTli2 = g.AttachStackBelow(tankTli1, reg.Get("tank_fl400"), stageIndex: 3);
        var engTli = g.AttachStackBelow(tankTli2, reg.Get("engine_swivel"), stageIndex: 3);

        // Stage 4: Heavy 2.5m Core Ascent Booster (Atlas RE-M3 + Titan-1600 + 4 fins)
        var decCore = g.AttachStackBelow(engTli, reg.Get("decoupler_stack_125"), stageIndex: 3);
        var tankHeavy = g.AttachStackBelow(decCore, reg.Get("tank_jumbo25"), stageIndex: 4);
        var tankHeavy2 = g.AttachStackBelow(tankHeavy, reg.Get("tank_jumbo25"), stageIndex: 4);
        g.AttachStackBelow(tankHeavy2, reg.Get("engine_mainsail"), stageIndex: 4);
        g.AttachRadialSymmetry(tankHeavy2, reg.Get("fin_stabilizer"), symmetryCount: 4, verticalOffsetMeters: -1.4, stageIndex: 4);

        return g;
    }

    /// <summary>
    /// Orbital research station placed in 100 km Aurelia orbit as a live rendezvous &amp; docking target.
    /// </summary>
    public static VesselGraph CreateApogeeStationAlpha(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "Apogee Station Alpha" };
        var core = new PartInstance(reg.Get("probe_octo")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(core);

        var topPort = g.AttachStackAbove(core, reg.Get("docking_port_jr"), stageIndex: 0);
        var sci = g.AttachStackBelow(core, reg.Get("science_bay"), stageIndex: 0);
        var fuel = g.AttachStackBelow(sci, reg.Get("tank_fl400"), stageIndex: 0);
        g.AttachRadialSymmetry(fuel, reg.Get("solar_panel"), symmetryCount: 4, verticalOffsetMeters: 0.2, stageIndex: 0);
        g.AttachRadialSymmetry(fuel, reg.Get("tank_mono_radial"), symmetryCount: 2, verticalOffsetMeters: -0.4, stageIndex: 0);
        g.AttachRadialSymmetry(sci, reg.Get("rcs_quad_block"), symmetryCount: 4, verticalOffsetMeters: 0.0, stageIndex: 0);
        var botPort = g.AttachStackBelow(fuel, reg.Get("docking_port_jr"), stageIndex: 0);
        botPort.LocalRotation = Quaterniond.FromAxisAngle(Vector3d.UnitX, System.Math.PI);

        return g;
    }

    /// <summary>
    /// RCS-equipped crewed orbital rendezvous &amp; docking craft with Clamp-O-Ring port and ~4,400 m/s Delta-V.
    /// </summary>
    public static VesselGraph CreateOrbitalShuttle(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "Gemini-Docking Rendezvous" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(pod);

        g.AttachStackAbove(pod, reg.Get("docking_port_jr"), stageIndex: 0);
        g.AttachRadialSymmetry(pod, reg.Get("chute_mk1"), symmetryCount: 2, verticalOffsetMeters: 0.2, stageIndex: 0);
        var shield = g.AttachStackBelow(pod, reg.Get("heatshield_125"), stageIndex: 0);
        var decPod = g.AttachStackBelow(shield, reg.Get("decoupler_stack_125"), stageIndex: 1);

        var orbTank = g.AttachStackBelow(decPod, reg.Get("tank_fl400"), stageIndex: 2);
        g.AttachRadialSymmetry(orbTank, reg.Get("rcs_quad_block"), symmetryCount: 4, verticalOffsetMeters: 0.55, stageIndex: 2);
        g.AttachRadialSymmetry(orbTank, reg.Get("tank_mono_radial"), symmetryCount: 2, verticalOffsetMeters: -0.25, stageIndex: 2);
        g.AttachRadialSymmetry(orbTank, reg.Get("solar_panel"), symmetryCount: 2, verticalOffsetMeters: 0.0, baseAngleRad: AstroConstants.HalfPi, stageIndex: 2);
        var orbEng = g.AttachStackBelow(orbTank, reg.Get("engine_terrier"), stageIndex: 2);

        var decAsc = g.AttachStackBelow(orbEng, reg.Get("decoupler_stack_125"), stageIndex: 2);
        var core1 = g.AttachStackBelow(decAsc, reg.Get("tank_fl800"), stageIndex: 3);
        var core2 = g.AttachStackBelow(core1, reg.Get("tank_fl400"), stageIndex: 3);
        g.AttachStackBelow(core2, reg.Get("engine_swivel"), stageIndex: 3);
        g.AttachRadialSymmetry(core2, reg.Get("fin_stabilizer"), symmetryCount: 4, verticalOffsetMeters: -0.5, stageIndex: 3);

        var radDecs = g.AttachRadialSymmetry(core1, reg.Get("decoupler_radial"), symmetryCount: 2, verticalOffsetMeters: -0.7, stageIndex: 3);
        foreach (var rd in radDecs)
        {
            Vector3d outDir = new Vector3d(rd.LocalPosition.X, 0.0, rd.LocalPosition.Z).Normalized;
            var srbDef = reg.Get("srb_hammer");
            var srb = new PartInstance(srbDef)
            {
                ParentInstanceId = rd.InstanceId,
                AttachmentMode = AttachmentMode.Radial,
                LocalPosition = rd.LocalPosition + outDir * (rd.Definition.RadiusMeters + srbDef.RadiusMeters * 0.9),
                LocalRotation = rd.LocalRotation,
                StageIndex = 4
            };
            g.AddPart(srb);
            g.AttachStackAbove(srb, reg.Get("nosecone_aero"), stageIndex: 4);
        }

        foreach (var p in g.Parts.Where(p => p.PartId == "engine_swivel"))
            p.StageIndex = 4;

        return g;
    }

    /// <summary>
    /// Atmospheric turbofan delta-wing jet / spaceplane trainer designed for SPH &amp; Aurelia Runway takeoff.
    /// </summary>
    public static VesselGraph CreateAeroDartJet(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "AeroDart Mk1 Jet" };
        var pod = new PartInstance(reg.Get("pod_mk1")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(pod);

        g.AttachStackAbove(pod, reg.Get("nosecone_aero"), stageIndex: 0);
        var body1 = g.AttachStackBelow(pod, reg.Get("tank_fl400"), stageIndex: 0);
        g.AttachRadialSymmetry(body1, reg.Get("air_intake"), symmetryCount: 2, verticalOffsetMeters: 0.4, stageIndex: 0);
        g.AttachRadialSymmetry(body1, reg.Get("wing_delta"), symmetryCount: 2, verticalOffsetMeters: -0.35, stageIndex: 0);
        g.AttachRadialSymmetry(body1, reg.Get("elevon_control"), symmetryCount: 2, verticalOffsetMeters: -0.9, stageIndex: 0);
        g.AttachRadialSymmetry(body1, reg.Get("wheel_gear"), symmetryCount: 2, verticalOffsetMeters: -0.4, baseAngleRad: AstroConstants.HalfPi, stageIndex: 0);
        g.AttachStackBelow(body1, reg.Get("jet_whiplash"), stageIndex: 1);

        return g;
    }

    /// <summary>
    /// Near Future SCANsat Orbital Mapping &amp; Ion Probe:
    /// Carries Radar Altimetry + Multispectral Biome scanners, Gigantor solar wings, Xenon + Hall-Effect Ion thruster,
    /// and a chemical orbital insertion booster.
    /// </summary>
    public static VesselGraph CreateScanSatIonProbe(PartRegistry reg)
    {
        var g = new VesselGraph { Name = "SCANsat-Ion Explorer" };
        var probe = new PartInstance(reg.Get("probe_octo")) { LocalPosition = Vector3d.Zero, StageIndex = 0 };
        g.AddPart(probe);

        g.AttachStackAbove(probe, reg.Get("antenna_comm16"), stageIndex: 0);
        g.AttachRadialSymmetry(probe, reg.Get("scan_radar_alt"), symmetryCount: 1, verticalOffsetMeters: 0.0, baseAngleRad: 0.0, stageIndex: 0);
        g.AttachRadialSymmetry(probe, reg.Get("scan_multispectral"), symmetryCount: 1, verticalOffsetMeters: 0.0, baseAngleRad: System.Math.PI, stageIndex: 0);

        var xeTank = g.AttachStackBelow(probe, reg.Get("tank_xenon"), stageIndex: 0);
        g.AttachRadialSymmetry(xeTank, reg.Get("solar_gigantor"), symmetryCount: 2, verticalOffsetMeters: 0.0, baseAngleRad: AstroConstants.HalfPi, stageIndex: 0);
        var ion = g.AttachStackBelow(xeTank, reg.Get("ion_dawn"), stageIndex: 0);

        var dec1 = g.AttachStackBelow(ion, reg.Get("decoupler_stack_125"), stageIndex: 1);
        var st1 = g.AttachStackBelow(dec1, reg.Get("tank_fl800"), stageIndex: 2);
        var st2 = g.AttachStackBelow(st1, reg.Get("tank_fl400"), stageIndex: 2);
        g.AttachRadialSymmetry(st2, reg.Get("fin_stabilizer"), symmetryCount: 4, verticalOffsetMeters: -0.4, stageIndex: 2);
        g.AttachStackBelow(st2, reg.Get("engine_swivel"), stageIndex: 2);

        return g;
    }
}
