using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Physics;
using Apogee.SimCore.Science;
using Apogee.SimCore.Vessel;

namespace Apogee.SimCore.Career;

public sealed record StageRecoveryResult(
    bool Recovered,
    string Method,
    double TerminalSpeedMs,
    double RefundFraction,
    double FundsRefunded,
    string SummaryMessage);

/// <summary>
/// StageRecovery mod equivalent:
/// When a booster stage is jettisoned on Aurelia, evaluates whether attached parachutes
/// (or a probe core + spare engine + ≥220 m/s Δv for SpaceX-style propulsive recovery!)
/// can safely bring the stage down, refunding Funds scaled by distance from Space Center.
/// </summary>
public static class StageRecoverySolver
{
    public static StageRecoveryResult EvaluateDetachedStage(
        VesselGraph detachedStage,
        CelestialBody body,
        double distanceFromSpaceCenterMeters,
        double strategyRecoveryBonusMultiplier = 1.0)
    {
        if (!body.IsHomeworld || detachedStage.PartCount == 0)
        {
            return new StageRecoveryResult(false, "None", 0.0, 0.0, 0.0, "Stage lost outside Aurelia.");
        }

        var massProps = CompoundBodySolver.Compute(detachedStage);
        double dryMassKg = System.Math.Max(20.0, detachedStage.Parts.Sum(p => p.ScaledDryMassKg));
        double totalChuteArea = detachedStage.Parts.Sum(p => p.Definition.ParachuteAreaM2 * p.ScaleFactor * p.ScaleFactor);
        double distRefundFrac = ScienceLedger.ComputeRecoveryRefundFraction(distanceFromSpaceCenterMeters, body.RadiusMeters);

        // 1. Parachute Recovery Check (v_term = sqrt(2*m*g / (rho_SL * Cd * A)))
        if (totalChuteArea > 5.0 && body.Atmosphere.HasAtmosphere)
        {
            double rhoSl = body.Atmosphere.GetDensityKgPerM3(0.0);
            double g = body.SurfaceGravity;
            double vTerm = System.Math.Sqrt((2.0 * dryMassKg * g) / System.Math.Max(0.1, rhoSl * 1.35 * totalChuteArea));

            if (vTerm <= 12.0)
            {
                double speedQuality = vTerm <= 7.0 ? 1.0 : System.Math.Clamp(1.0 - (vTerm - 7.0) / 10.0, 0.55, 1.0);
                double effectiveFrac = System.Math.Clamp(distRefundFrac * speedQuality * strategyRecoveryBonusMultiplier, 0.0, 0.98);
                double refund = System.Math.Round(detachedStage.TotalCostFunds * effectiveFrac);
                return new StageRecoveryResult(
                    Recovered: true,
                    Method: "Parachute",
                    TerminalSpeedMs: vTerm,
                    RefundFraction: effectiveFrac,
                    FundsRefunded: refund,
                    SummaryMessage: $"STAGE RECOVERED (Chutes {vTerm:F1} m/s): +${refund:N0} ({effectiveFrac * 100.0:F0}%)!");
            }

            return new StageRecoveryResult(
                Recovered: false,
                Method: "ParachuteTooFast",
                TerminalSpeedMs: vTerm,
                RefundFraction: 0.0,
                FundsRefunded: 0.0,
                SummaryMessage: $"Jettisoned stage destroyed on impact ({vTerm:F1} m/s — add more parachutes for StageRecovery!).");
        }

        // 2. SpaceX-style Powered Propulsive Recovery Check (Probe Core + Engine + ≥220 m/s remaining Δv)
        bool hasProbe = detachedStage.Parts.Any(p => p.Definition.Category == "Command");
        if (hasProbe)
        {
            var dv = DeltaVCalculator.Compute(detachedStage);
            double firstTwr = dv.Stages.FirstOrDefault(s => s.ActiveEngineCount > 0)?.TwrSeaLevel ?? 0.0;
            if (dv.TotalDeltaVSeaLevel >= 220.0 && firstTwr >= 1.15)
            {
                double effectiveFrac = System.Math.Clamp(distRefundFrac * 0.92 * strategyRecoveryBonusMultiplier, 0.0, 0.98);
                double refund = System.Math.Round(detachedStage.TotalCostFunds * effectiveFrac);
                return new StageRecoveryResult(
                    Recovered: true,
                    Method: "Propulsive",
                    TerminalSpeedMs: 2.5,
                    RefundFraction: effectiveFrac,
                    FundsRefunded: refund,
                    SummaryMessage: $"BOOSTER PROP-LANDED (Autonomous RTLS): +${refund:N0} ({effectiveFrac * 100.0:F0}%)!");
            }
        }

        return new StageRecoveryResult(
            Recovered: false,
            Method: "Unrecoverable",
            TerminalSpeedMs: 120.0,
            RefundFraction: 0.0,
            FundsRefunded: 0.0,
            SummaryMessage: "Stage expended (attach chutes or probe + reserve fuel for StageRecovery).");
    }
}
