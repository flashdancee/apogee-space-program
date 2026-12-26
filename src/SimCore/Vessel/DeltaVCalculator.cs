using Apogee.SimCore.Math;

namespace Apogee.SimCore.Vessel;

public sealed record StageDeltaVStats(
    int StageIndex,
    double StartMassKg,
    double EndMassKg,
    double ThrustSeaLevelKN,
    double ThrustVacuumKN,
    double TwrSeaLevel,
    double TwrVacuum,
    double EffectiveIspSeaLevel,
    double EffectiveIspVacuum,
    double DeltaVSeaLevel,
    double DeltaVVacuum,
    double BurnTimeSeconds,
    int ActiveEngineCount);

public sealed record VesselDeltaVReport(
    List<StageDeltaVStats> Stages,
    double TotalDeltaVSeaLevel,
    double TotalDeltaVVacuum,
    double WetMassKg,
    double DryMassKg);

/// <summary>
/// Stage-by-stage Tsiolkovsky Delta-V and TWR simulator for VAB design and flight telemetry.
/// Simulates exact stage activation, crossfeed-isolated fuel consumption, and decoupler mass drop.
/// </summary>
public static class DeltaVCalculator
{
    public static VesselDeltaVReport Compute(VesselGraph vessel, double referenceGravityMs2 = AstroConstants.StandardGravity)
    {
        if (vessel.PartCount == 0)
            return new VesselDeltaVReport([], 0.0, 0.0, 0.0, 0.0);

        var sim = vessel.Clone();
        double initialWet = sim.Parts.Sum(p => p.TotalMassKg);
        double initialDry = sim.Parts.Sum(p => p.ScaledDryMassKg);

        int maxStage = sim.MaxStageIndex;
        var stageStats = new List<StageDeltaVStats>();

        for (int stage = maxStage; stage >= 0; stage--)
        {
            // Activate this stage (ignites engines, drops decouplers for this stage)
            sim.ActivateStage(stage);

            double startMass = sim.Parts.Sum(p => p.TotalMassKg);
            if (startMass <= 1e-3)
                continue;

            var burningEngines = sim.Parts
                .Where(p => p.IsEngineActive && p.Definition.Engine is not null)
                .ToList();

            if (burningEngines.Count == 0)
            {
                stageStats.Add(new StageDeltaVStats(
                    StageIndex: stage,
                    StartMassKg: startMass,
                    EndMassKg: startMass,
                    ThrustSeaLevelKN: 0.0,
                    ThrustVacuumKN: 0.0,
                    TwrSeaLevel: 0.0,
                    TwrVacuum: 0.0,
                    EffectiveIspSeaLevel: 0.0,
                    EffectiveIspVacuum: 0.0,
                    DeltaVSeaLevel: 0.0,
                    DeltaVVacuum: 0.0,
                    BurnTimeSeconds: 0.0,
                    ActiveEngineCount: 0));
                continue;
            }

            // Compute initial stage thrust & Isp from engines that actually have fuel available
            double totalThrustVacN = 0.0;
            double totalThrustSlN = 0.0;
            double totalFlowKgPerSec = 0.0;
            int fueledEngines = 0;

            foreach (var engPart in burningEngines)
            {
                if (!HasAnyFuelForEngine(sim, engPart))
                    continue;
                var spec = engPart.Definition.Engine!;
                double scaleSq = engPart.ScaleFactor * engPart.ScaleFactor;
                totalThrustVacN += spec.GetThrustNewtonsAtPressure(0.0) * scaleSq;
                totalThrustSlN += spec.GetThrustNewtonsAtPressure(1.0) * scaleSq;
                totalFlowKgPerSec += spec.GetFullThrottleMassFlowKgPerSec() * scaleSq;
                fueledEngines++;
            }

            if (fueledEngines == 0 || totalFlowKgPerSec <= 1e-9)
            {
                stageStats.Add(new StageDeltaVStats(
                    stage, startMass, startMass, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
                continue;
            }

            double effIspVac = totalThrustVacN / (totalFlowKgPerSec * AstroConstants.StandardGravity);
            double effIspSl = totalThrustSlN / (totalFlowKgPerSec * AstroConstants.StandardGravity);

            // Adaptive dt so high-Isp Ion engines (hours of burn time) simulate accurately within maxSteps
            double dt = effIspVac > 1200.0 ? 2.5 : 0.25;
            double burnTime = 0.0;
            double stageDvVac = 0.0;
            double stageDvSl = 0.0;
            const int maxSteps = 20_000;

            for (int step = 0; step < maxSteps; step++)
            {
                double massBefore = sim.Parts.Sum(p => p.TotalMassKg);
                double stepThrustVac = 0.0;
                double stepThrustSl = 0.0;
                bool anyBurned = false;

                foreach (var engPart in burningEngines)
                {
                    if (sim.TryConsumeEnginePropellant(engPart, 1.0, dt, out double frac))
                    {
                        var spec = engPart.Definition.Engine!;
                        double scaleSq = engPart.ScaleFactor * engPart.ScaleFactor;
                        stepThrustVac += spec.GetThrustNewtonsAtPressure(0.0) * scaleSq * frac;
                        stepThrustSl += spec.GetThrustNewtonsAtPressure(1.0) * scaleSq * frac;
                        anyBurned = true;
                    }
                }

                if (!anyBurned)
                    break;

                double massAfter = sim.Parts.Sum(p => p.TotalMassKg);
                double avgMass = 0.5 * (massBefore + massAfter);
                if (avgMass > 1e-3)
                {
                    stageDvVac += (stepThrustVac / avgMass) * dt;
                    stageDvSl += (stepThrustSl / avgMass) * dt;
                }
                burnTime += dt;
            }

            double endMass = sim.Parts.Sum(p => p.TotalMassKg);
            double weightN = startMass * System.Math.Max(0.01, referenceGravityMs2);

            stageStats.Add(new StageDeltaVStats(
                StageIndex: stage,
                StartMassKg: startMass,
                EndMassKg: endMass,
                ThrustSeaLevelKN: totalThrustSlN / 1000.0,
                ThrustVacuumKN: totalThrustVacN / 1000.0,
                TwrSeaLevel: totalThrustSlN / weightN,
                TwrVacuum: totalThrustVacN / weightN,
                EffectiveIspSeaLevel: effIspSl,
                EffectiveIspVacuum: effIspVac,
                DeltaVSeaLevel: stageDvSl,
                DeltaVVacuum: stageDvVac,
                BurnTimeSeconds: burnTime,
                ActiveEngineCount: fueledEngines));
        }

        return new VesselDeltaVReport(
            Stages: stageStats,
            TotalDeltaVSeaLevel: stageStats.Sum(s => s.DeltaVSeaLevel),
            TotalDeltaVVacuum: stageStats.Sum(s => s.DeltaVVacuum),
            WetMassKg: initialWet,
            DryMassKg: initialDry);
    }

    private static bool HasAnyFuelForEngine(VesselGraph vessel, PartInstance engPart)
    {
        var spec = engPart.Definition.Engine;
        if (spec is null) return false;
        if (string.Equals(spec.PropellantType, "SolidFuel", StringComparison.OrdinalIgnoreCase))
            return engPart.GetResource("SolidFuel") > 1e-6;
        if (string.Equals(spec.PropellantType, "XenonElectric", StringComparison.OrdinalIgnoreCase))
            return vessel.Parts.Any(p => p.GetResource("XenonGas") > 1e-6);

        var connected = vessel.GetFuelConnectedParts(engPart);
        if (string.Equals(spec.PropellantType, "LiquidFuelOnly", StringComparison.OrdinalIgnoreCase) || spec.RequiresIntakeAir)
            return connected.Any(p => p.GetResource("LiquidFuel") > 1e-6);

        return connected.Any(p => p.GetResource("LiquidFuel") > 1e-6)
            && connected.Any(p => p.GetResource("Oxidizer") > 1e-6);
    }
}
