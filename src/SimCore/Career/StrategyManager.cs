namespace Apogee.SimCore.Career;

public sealed record SpaceProgramStrategy(
    string Id,
    string Title,
    string Description,
    double ActivationCostFunds,
    double PartCostMultiplier,
    double RecoveryRefundMultiplier,
    double TransmittedScienceMultiplier,
    double LunarRewardMultiplier,
    double ReputationGainMultiplier);

/// <summary>
/// Strategia mod equivalent:
/// Lets the player adopt a meaningful Space Program Strategy at Space Center Administration
/// (e.g. Uncrewed Probes First, Reusable Booster Program, Selene &amp; Mintaka Initiative,
/// Public Outreach, or Mass Production) that genuinely reshapes Career economics!
/// </summary>
public sealed class StrategyManager
{
    private readonly List<SpaceProgramStrategy> _strategies =
    [
        new("probes_first",
            "Uncrewed Probes First",
            "+30% Science from Transmitted & SCANsat data  •  -10% Spacecraft Launch Cost",
            ActivationCostFunds: 5_000.0,
            PartCostMultiplier: 0.90,
            RecoveryRefundMultiplier: 1.0,
            TransmittedScienceMultiplier: 1.30,
            LunarRewardMultiplier: 1.0,
            ReputationGainMultiplier: 1.0),

        new("reusable_launchers",
            "Reusable Booster Program",
            "+25% Funds refunded from StageRecovery & Vessel Recovery (caps at 98%)",
            ActivationCostFunds: 6_000.0,
            PartCostMultiplier: 1.0,
            RecoveryRefundMultiplier: 1.25,
            TransmittedScienceMultiplier: 1.0,
            LunarRewardMultiplier: 1.0,
            ReputationGainMultiplier: 1.05),

        new("lunar_push",
            "Selene & Mintaka Initiative",
            "+40% Funds & Science on Lunar Contracts and Moon World-Firsts",
            ActivationCostFunds: 12_000.0,
            PartCostMultiplier: 1.0,
            RecoveryRefundMultiplier: 1.0,
            TransmittedScienceMultiplier: 1.0,
            LunarRewardMultiplier: 1.40,
            ReputationGainMultiplier: 1.15),

        new("public_outreach",
            "Public Outreach & STEM Campaign",
            "+40% Reputation gains (unlocking higher-prestige contracts faster)",
            ActivationCostFunds: 4_000.0,
            PartCostMultiplier: 1.0,
            RecoveryRefundMultiplier: 1.0,
            TransmittedScienceMultiplier: 1.05,
            LunarRewardMultiplier: 1.0,
            ReputationGainMultiplier: 1.40),

        new("mass_production",
            "Mass Production Initiative",
            "-20% Rocket & Spaceplane purchase costs across VAB and SPH",
            ActivationCostFunds: 10_000.0,
            PartCostMultiplier: 0.80,
            RecoveryRefundMultiplier: 0.95,
            TransmittedScienceMultiplier: 1.0,
            LunarRewardMultiplier: 1.0,
            ReputationGainMultiplier: 1.0)
    ];

    public IReadOnlyList<SpaceProgramStrategy> AllStrategies => _strategies;
    public string? ActiveStrategyId { get; private set; }

    public SpaceProgramStrategy? ActiveStrategy =>
        ActiveStrategyId is null
            ? null
            : _strategies.FirstOrDefault(s => string.Equals(s.Id, ActiveStrategyId, StringComparison.OrdinalIgnoreCase));

    public bool TryActivateStrategy(string strategyId, ref double funds, GameMode mode)
    {
        var strat = _strategies.FirstOrDefault(s => string.Equals(s.Id, strategyId, StringComparison.OrdinalIgnoreCase));
        if (strat is null) return false;
        if (string.Equals(ActiveStrategyId, strat.Id, StringComparison.OrdinalIgnoreCase))
            return true;

        if (mode == GameMode.Career)
        {
            if (funds + 1e-6 < strat.ActivationCostFunds)
                return false;
            funds = System.Math.Max(0.0, funds - strat.ActivationCostFunds);
        }

        ActiveStrategyId = strat.Id;
        return true;
    }

    public void ClearStrategy() => ActiveStrategyId = null;
    public void RestoreActiveStrategy(string? id) => ActiveStrategyId = string.IsNullOrWhiteSpace(id) ? null : id;

    public double PartCostMultiplier => ActiveStrategy?.PartCostMultiplier ?? 1.0;
    public double RecoveryRefundMultiplier => ActiveStrategy?.RecoveryRefundMultiplier ?? 1.0;
    public double TransmittedScienceMultiplier => ActiveStrategy?.TransmittedScienceMultiplier ?? 1.0;
    public double LunarRewardMultiplier => ActiveStrategy?.LunarRewardMultiplier ?? 1.0;
    public double ReputationGainMultiplier => ActiveStrategy?.ReputationGainMultiplier ?? 1.0;
}
