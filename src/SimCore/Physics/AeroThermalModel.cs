using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Physics;

public sealed record AeroThermalResult(
    Vector3d NetForceWorld,
    Vector3d NetTorqueWorld,
    double DynamicPressurePa,
    double MachNumber,
    double MaxPartTemperatureK,
    double MaxThermalFraction,
    double PeakHeatFluxWPerM2,
    List<string> OverheatedPartIds);

/// <summary>
/// Aerodynamic drag, fin stability lift/torque, two-stage parachute drag, and convective reentry heating
/// with directional ablative heat-shield protection.
/// </summary>
public static class AeroThermalModel
{
    public static AeroThermalResult Step(
        VesselGraph vessel,
        CompoundMassProperties massProps,
        AtmosphereModel atmosphere,
        double altitudeAslMeters,
        double altitudeAglMeters,
        Vector3d vesselVelocityAirRelWorld,
        Quaterniond vesselOrientationWorld,
        double dt)
    {
        double rho = atmosphere.GetDensityKgPerM3(altitudeAslMeters);
        double pressureAtm = atmosphere.GetPressureAtm(altitudeAslMeters);
        double ambientTempK = atmosphere.GetTemperatureK(altitudeAslMeters);
        double speed = vesselVelocityAirRelWorld.Length;

        var overheated = new List<string>();

        if (rho <= 1e-9 || speed < 1e-3)
        {
            // Cool parts gradually toward ambient/space radiative equilibrium
            double maxT = 0.0;
            double maxFrac = 0.0;
            foreach (var part in vessel.Parts)
            {
                part.TemperatureK = CoolRadiatively(part.TemperatureK, System.Math.Max(200.0, ambientTempK), dt);
                maxT = System.Math.Max(maxT, part.TemperatureK);
                maxFrac = System.Math.Max(maxFrac, part.TemperatureK / System.Math.Max(1.0, part.Definition.MaxTempK));
            }
            return new AeroThermalResult(Vector3d.Zero, Vector3d.Zero, 0.0, 0.0, maxT, maxFrac, 0.0, overheated);
        }

        double soundSpeed = atmosphere.GetSpeedOfSound(altitudeAslMeters);
        double mach = speed / System.Math.Max(10.0, soundSpeed);
        double dynamicPressure = 0.5 * rho * speed * speed;

        // Transonic wave-drag bump peaking around Mach 1.05
        double machMultiplier = 1.0 + 0.85 * System.Math.Exp(-System.Math.Pow((mach - 1.08) / 0.35, 2.0));

        Vector3d airDirWorld = vesselVelocityAirRelWorld / speed;
        Vector3d dragDirWorld = -airDirWorld;

        // Rocket nose axis in world space (+Y in vessel local space)
        Vector3d rocketUpWorld = vesselOrientationWorld.Rotate(Vector3d.UnitY).Normalized;
        // Dot(rocketUp, -airDir): +1 when flying butt-first (retrograde reentry!), -1 when flying nose-first
        double retrogradeAlignment = Vector3d.Dot(rocketUpWorld, dragDirWorld);

        // Check if vessel has an active ablative heat shield facing into the airflow
        PartInstance? activeShield = vessel.Parts.FirstOrDefault(p =>
            p.Definition.HeatShield is not null && p.GetResource("Ablator") > 1e-3);
        double shieldProtection = 0.0;
        if (activeShield?.Definition.HeatShield is { } hsSpec && retrogradeAlignment > 0.55)
        {
            double alignmentBlend = System.Math.Clamp((retrogradeAlignment - 0.55) / 0.35, 0.0, 1.0);
            shieldProtection = hsSpec.FluxReductionFactor * alignmentBlend;
        }

        // Sutton-Graves convective heating flux calibrated for 1/10th-scale orbital velocities (2,200-3,100 m/s)
        double convectiveFlux = speed > 450.0
            ? 3.2e-3 * System.Math.Sqrt(rho) * speed * speed * speed
            : 0.0;

        Vector3d netForce = Vector3d.Zero;
        Vector3d netTorque = Vector3d.Zero;
        double maxTemp = 0.0;
        double maxThermalFrac = 0.0;

        foreach (var part in vessel.Parts)
        {
            var def = part.Definition;
            Vector3d rArmWorld = vesselOrientationWorld.Rotate(part.LocalPosition - massProps.CenterOfMassLocal);

            // 1. Body drag (scales slightly higher at high AoA)
            double aoaSin = Vector3d.Cross(rocketUpWorld, airDirWorld).Length;
            double effectiveCd = def.DragCoefficient * machMultiplier * (1.0 + 1.8 * aoaSin);
            double dragForceMag = dynamicPressure * effectiveCd * def.CrossSectionAreaM2;

            // 2. Parachute state transitions & canopy drag
            if (def.Parachute is { } chute)
            {
                if (part.ParachuteState == ParachuteState.Armed &&
                    pressureAtm >= chute.MinDeployPressureAtm &&
                    speed <= chute.MaxSafeDeploySpeedMs)
                {
                    part.ParachuteState = altitudeAglMeters <= chute.FullDeployAltitudeAglM
                        ? ParachuteState.FullyDeployed
                        : ParachuteState.SemiDeployed;
                }
                else if (part.ParachuteState == ParachuteState.SemiDeployed &&
                         altitudeAglMeters <= chute.FullDeployAltitudeAglM)
                {
                    part.ParachuteState = ParachuteState.FullyDeployed;
                }

                double targetArea = 0.0;
                if (part.ParachuteState == ParachuteState.SemiDeployed)
                {
                    part.ParachuteDeployFraction = System.Math.Min(0.25, part.ParachuteDeployFraction + dt * 0.45);
                    targetArea = chute.SemiDeployedAreaM2 * (part.ParachuteDeployFraction / 0.25);
                }
                else if (part.ParachuteState == ParachuteState.FullyDeployed)
                {
                    part.ParachuteDeployFraction = System.Math.Min(1.0, part.ParachuteDeployFraction + dt * 0.5);
                    targetArea = chute.SemiDeployedAreaM2 + (chute.FullyDeployedAreaM2 - chute.SemiDeployedAreaM2) * part.ParachuteDeployFraction;
                }
                if (targetArea > 0.0)
                    dragForceMag += dynamicPressure * 1.45 * targetArea;
            }

            Vector3d partForce = dragDirWorld * dragForceMag;

            // 3. Stabilizing fin lateral restoring force (weathercock stability when behind CoM!)
            if (def.LiftAreaM2 > 0.0)
            {
                Vector3d lateralAir = Vector3d.ProjectOnPlane(vesselVelocityAirRelWorld, rocketUpWorld);
                double lateralSpeed = lateralAir.Length;
                if (lateralSpeed > 0.5)
                {
                    double liftMag = 0.5 * rho * speed * lateralSpeed * def.LiftAreaM2 * 2.4;
                    partForce += (-lateralAir / lateralSpeed) * liftMag;
                }
            }

            netForce += partForce;
            netTorque += Vector3d.Cross(rArmWorld, partForce);

            // 4. Thermal heating & heat shield ablation
            double partFlux = convectiveFlux;
            if (part == activeShield && def.HeatShield is { } shieldSpec)
            {
                double ablator = part.GetResource("Ablator");
                // Shield absorbs heat and uses ablator pyrolysis to reject peak heat load
                if (part.TemperatureK >= shieldSpec.AblationTempK && partFlux > 10_000.0 && ablator > 1e-3)
                {
                    double ablated = System.Math.Min(ablator, partFlux * shieldSpec.PyrolysisLossRate * 0.006 * dt);
                    part.Resources["Ablator"] = System.Math.Max(0.0, ablator - ablated);
                    partFlux *= (1.0 - shieldSpec.FluxReductionFactor * 0.85);
                }
                else
                {
                    partFlux *= 0.65;
                }
            }
            else if (shieldProtection > 0.0)
            {
                partFlux *= (1.0 - shieldProtection);
            }

            double heatCapacity = System.Math.Max(150.0, def.DryMassKg * 850.0);
            double absorbedPowerW = partFlux * System.Math.Max(0.25, def.CrossSectionAreaM2);
            double dTHeat = (absorbedPowerW / heatCapacity) * dt;

            part.TemperatureK = CoolRadiatively(part.TemperatureK + dTHeat, ambientTempK, dt);

            double frac = part.TemperatureK / System.Math.Max(1.0, def.MaxTempK);
            maxTemp = System.Math.Max(maxTemp, part.TemperatureK);
            maxThermalFrac = System.Math.Max(maxThermalFrac, frac);

            if (part.TemperatureK > def.MaxTempK)
                overheated.Add(part.InstanceId);
        }

        // Numerical stability invariant: drag over dt cannot reverse air-relative velocity vector
        if (dt > 1e-6)
        {
            double maxStableForce = 0.85 * massProps.TotalMassKg * speed / dt;
            double forceMag = netForce.Length;
            if (forceMag > maxStableForce && forceMag > 1e-6)
            {
                double scale = maxStableForce / forceMag;
                netForce *= scale;
                netTorque *= scale;
            }
        }

        return new AeroThermalResult(
            NetForceWorld: netForce,
            NetTorqueWorld: netTorque,
            DynamicPressurePa: dynamicPressure,
            MachNumber: mach,
            MaxPartTemperatureK: maxTemp,
            MaxThermalFraction: maxThermalFrac,
            PeakHeatFluxWPerM2: convectiveFlux,
            OverheatedPartIds: overheated);
    }

    private static double CoolRadiatively(double tempK, double ambientK, double dt)
    {
        if (dt <= 0.0) return tempK;
        // Realistic Stefan-Boltzmann radiative + gentle ambient convective cooling
        double diff = tempK - ambientK;
        if (System.Math.Abs(diff) < 0.01) return ambientK;
        double coolRate = (0.012 + 2.5e-12 * tempK * tempK * tempK) * dt;
        return tempK - diff * System.Math.Clamp(coolRate, 0.0, 0.25);
    }
}
