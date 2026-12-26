using System.Text.Json;

namespace Apogee.SimCore.Career;

public enum ContractGoalType
{
    ReachAltitude,
    ReachSpeed,
    GatherScienceFromBody,
    AchieveOrbit,
    EnterBodySoI,
    DockWithVessel,
    PlantFlagOnBody,
    RecoverSafelyAfterAltitude,
    TestPartAtAltitude,
    ScanCoverage
}

public sealed class ContractDefinition
{
    public string Id { get; init; } = "";
    public string Agency { get; init; } = "Aurelia World-Firsts Society";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public int PrestigeStars { get; init; } = 1; // 1 = Trivial, 2 = Significant, 3 = Exceptional
    public ContractGoalType GoalType { get; init; }
    public string TargetBodyId { get; init; } = "aurelia";
    public double TargetValueMeters { get; init; }
    public string? RequiredPartId { get; init; }
    public double AdvanceFunds { get; init; }
    public double RewardFunds { get; init; }
    public double RewardScience { get; init; }
    public double RewardReputation { get; init; } = 5.0;
    public double FailurePenaltyFunds { get; init; }
    public string? PrerequisiteContractId { get; init; }
    public bool IsStoryline { get; init; } = true;
}

public readonly record struct FlightContractSnapshot(
    string CurrentBodyId,
    double AltitudeAslMeters,
    double SurfaceSpeedMs,
    double PeriapsisAltitudeMeters,
    double ApoapsisAltitudeMeters,
    bool IsHyperbolic,
    bool IsLanded,
    double MaxAltitudeMeters,
    bool HasDockedThisMission,
    bool HasGatheredScienceOnBodyThisMission,
    IReadOnlySet<string> ActiveVesselPartIds,
    IReadOnlySet<string> BodiesWithPlantedFlags,
    double ScanCoveragePercentOnBody = 0.0);

/// <summary>
/// Full KSP-authentic Mission Control Contract Manager:
/// - Explicit Accept (paying Advance Funds up to Mission Control active slot limit), Decline, and Cancel
/// - Storyline progression contracts ("Launch our first vessel! Reach 1,000 m", "Gather Science", "Escape Atmosphere", "Orbit", "Dock", "Moon")
/// - Dynamic Procedural Contract Generator offering fresh altitude/speed/science/orbit contracts scaled to Reputation
/// - Reputation-scaled payouts and persistent save/restore
/// </summary>
public sealed class ContractManager
{
    private readonly List<ContractDefinition> _allContracts = [];
    private readonly HashSet<string> _acceptedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _completedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _declinedIds = new(StringComparer.OrdinalIgnoreCase);
    private int _proceduralCounter = 1;

    public IReadOnlyList<ContractDefinition> AllContracts => _allContracts;
    public IReadOnlyCollection<string> AcceptedIds => _acceptedIds;
    public IReadOnlyCollection<string> CompletedIds => _completedIds;

    public IEnumerable<ContractDefinition> ActiveContracts =>
        _allContracts.Where(c => _acceptedIds.Contains(c.Id) && !_completedIds.Contains(c.Id));

    public IEnumerable<ContractDefinition> CompletedContracts =>
        _allContracts.Where(c => _completedIds.Contains(c.Id));

    public IEnumerable<ContractDefinition> AvailableContracts =>
        _allContracts.Where(c =>
            !_acceptedIds.Contains(c.Id) &&
            !_completedIds.Contains(c.Id) &&
            !_declinedIds.Contains(c.Id) &&
            (string.IsNullOrEmpty(c.PrerequisiteContractId) || _completedIds.Contains(c.PrerequisiteContractId)));

    public static ContractManager LoadFromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<ContractPackDto>(json, JsonOpts)
            ?? throw new InvalidDataException("Invalid contracts JSON.");
        var mgr = new ContractManager();
        mgr._allContracts.AddRange(dto.Contracts);
        mgr.EnsureProceduralOffers(reputation: 0.0);
        return mgr;
    }

    public static ContractManager LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

    public void RestoreState(IEnumerable<string> acceptedIds, IEnumerable<string> completedIds, double reputation = 0.0)
    {
        _acceptedIds.Clear();
        _completedIds.Clear();
        _declinedIds.Clear();
        foreach (string id in acceptedIds) _acceptedIds.Add(id);
        foreach (string id in completedIds) _completedIds.Add(id);
        EnsureProceduralOffers(reputation);
    }

    /// <summary>
    /// Accepts an available contract if within Mission Control's active slot limit, paying out AdvanceFunds immediately.
    /// </summary>
    public bool TryAcceptContract(string contractId, int maxActiveSlots, ref double funds, out ContractDefinition? accepted)
    {
        accepted = null;
        if (ActiveContracts.Count() >= maxActiveSlots)
            return false;

        var def = AvailableContracts.FirstOrDefault(c => string.Equals(c.Id, contractId, StringComparison.OrdinalIgnoreCase));
        if (def is null)
            return false;

        _acceptedIds.Add(def.Id);
        funds += def.AdvanceFunds;
        accepted = def;
        return true;
    }

    /// <summary>
    /// Simple overload for tests or Sandbox without slot/advance gating.
    /// </summary>
    public bool AcceptContract(string contractId)
    {
        double dummy = 0.0;
        return TryAcceptContract(contractId, int.MaxValue, ref dummy, out _);
    }

    public bool DeclineContract(string contractId, double reputation = 0.0)
    {
        var def = AvailableContracts.FirstOrDefault(c => string.Equals(c.Id, contractId, StringComparison.OrdinalIgnoreCase));
        if (def is null || def.IsStoryline)
            return false;
        _declinedIds.Add(def.Id);
        EnsureProceduralOffers(reputation);
        return true;
    }

    public bool CancelActiveContract(string contractId, ref double funds, ref double reputation)
    {
        var def = ActiveContracts.FirstOrDefault(c => string.Equals(c.Id, contractId, StringComparison.OrdinalIgnoreCase));
        if (def is null)
            return false;

        _acceptedIds.Remove(def.Id);
        double penalty = def.FailurePenaltyFunds > 0 ? def.FailurePenaltyFunds : def.AdvanceFunds;
        funds = System.Math.Max(0.0, funds - penalty);
        reputation = System.Math.Max(0.0, reputation - 5.0);
        return true;
    }

    /// <summary>
    /// Evaluates active contracts against live flight telemetry and returns newly completed contracts.
    /// </summary>
    public List<ContractDefinition> EvaluateFlight(FlightContractSnapshot snap, double currentReputation = 0.0)
    {
        var newlyCompleted = new List<ContractDefinition>();
        foreach (var c in ActiveContracts.ToList())
        {
            if (IsGoalSatisfied(c, snap))
            {
                _completedIds.Add(c.Id);
                _acceptedIds.Remove(c.Id);
                newlyCompleted.Add(c);
            }
        }

        if (newlyCompleted.Count > 0)
            EnsureProceduralOffers(currentReputation);

        return newlyCompleted;
    }

    /// <summary>
    /// Ensures Mission Control always has procedural agency contracts available alongside storyline contracts,
    /// scaled to the player's progression and Reputation so Career mode never stalls.
    /// </summary>
    public void EnsureProceduralOffers(double reputation)
    {
        int availableProcedural = AvailableContracts.Count(c => !c.IsStoryline);
        double repMult = 1.0 + System.Math.Clamp(reputation / 1000.0, 0.0, 0.75);
        bool reachedSpace = _completedIds.Contains("escape_atmosphere");
        bool reachedOrbit = _completedIds.Contains("aurelia_orbit");

        while (availableProcedural < 3)
        {
            int idx = _proceduralCounter++;
            ContractDefinition generated;

            if (!reachedSpace)
            {
                double alt = 2_000.0 + (idx % 4) * 4_500.0;
                double spd = 200.0 + (idx % 3) * 140.0;
                generated = (idx % 2 == 0)
                    ? new ContractDefinition
                    {
                        Id = $"proc_alt_{idx}",
                        Agency = "Stratos Aerospace Testing",
                        Title = $"High-Altitude Sounding Test ({alt / 1000.0:F1} km)",
                        Description = $"Fly an instrumented test vehicle above {alt:N0} m in Aurelia's atmosphere.",
                        PrestigeStars = 1,
                        GoalType = ContractGoalType.ReachAltitude,
                        TargetBodyId = "aurelia",
                        TargetValueMeters = alt,
                        AdvanceFunds = System.Math.Round(2_500.0 * repMult),
                        RewardFunds = System.Math.Round(8_500.0 * repMult),
                        RewardScience = 4.0,
                        RewardReputation = 6.0,
                        IsStoryline = false
                    }
                    : new ContractDefinition
                    {
                        Id = $"proc_spd_{idx}",
                        Agency = "Jeb's Junkyard & Propulsion",
                        Title = $"Aerodynamic Speed Trial ({spd:F0} m/s)",
                        Description = $"Accelerate a test vehicle to at least {spd:F0} m/s within Aurelia's airspace.",
                        PrestigeStars = 1,
                        GoalType = ContractGoalType.ReachSpeed,
                        TargetBodyId = "aurelia",
                        TargetValueMeters = spd,
                        AdvanceFunds = System.Math.Round(2_200.0 * repMult),
                        RewardFunds = System.Math.Round(7_800.0 * repMult),
                        RewardScience = 4.0,
                        RewardReputation = 6.0,
                        IsStoryline = false
                    };
            }
            else if (!reachedOrbit)
            {
                double alt = 85_000.0 + (idx % 3) * 35_000.0;
                generated = new ContractDefinition
                {
                    Id = $"proc_suborb_{idx}",
                    Agency = "Ionic Symphonic Research",
                    Title = $"Suborbital Space Research ({alt / 1000.0:F0} km)",
                    Description = $"Reach {alt / 1000.0:F0} km altitude and safely recover the test vehicle on Aurelia.",
                    PrestigeStars = 2,
                    GoalType = ContractGoalType.RecoverSafelyAfterAltitude,
                    TargetBodyId = "aurelia",
                    TargetValueMeters = alt,
                    AdvanceFunds = System.Math.Round(6_000.0 * repMult),
                    RewardFunds = System.Math.Round(19_000.0 * repMult),
                    RewardScience = 8.0,
                    RewardReputation = 12.0,
                    IsStoryline = false
                };
            }
            else
            {
                double peAlt = 80_000.0 + (idx % 3) * 40_000.0;
                generated = new ContractDefinition
                {
                    Id = $"proc_orb_{idx}",
                    Agency = "Orbital Dynamics Corp",
                    Title = $"Commercial Orbit Insertion ({peAlt / 1000.0:F0} km)",
                    Description = $"Place a spacecraft into a stable orbit around Aurelia with Periapsis above {peAlt / 1000.0:F0} km.",
                    PrestigeStars = 2,
                    GoalType = ContractGoalType.AchieveOrbit,
                    TargetBodyId = "aurelia",
                    TargetValueMeters = peAlt,
                    AdvanceFunds = System.Math.Round(12_000.0 * repMult),
                    RewardFunds = System.Math.Round(34_000.0 * repMult),
                    RewardScience = 12.0,
                    RewardReputation = 18.0,
                    IsStoryline = false
                };
            }

            _allContracts.Add(generated);
            availableProcedural++;
        }
    }

    private static bool IsGoalSatisfied(ContractDefinition c, FlightContractSnapshot snap)
    {
        bool bodyMatch = string.Equals(snap.CurrentBodyId, c.TargetBodyId, StringComparison.OrdinalIgnoreCase);
        return c.GoalType switch
        {
            ContractGoalType.ReachAltitude =>
                bodyMatch && snap.AltitudeAslMeters >= c.TargetValueMeters,
            ContractGoalType.ReachSpeed =>
                bodyMatch && snap.SurfaceSpeedMs >= c.TargetValueMeters,
            ContractGoalType.GatherScienceFromBody =>
                bodyMatch && snap.HasGatheredScienceOnBodyThisMission,
            ContractGoalType.AchieveOrbit =>
                bodyMatch && !snap.IsHyperbolic && snap.PeriapsisAltitudeMeters >= c.TargetValueMeters,
            ContractGoalType.EnterBodySoI =>
                bodyMatch,
            ContractGoalType.DockWithVessel =>
                snap.HasDockedThisMission,
            ContractGoalType.PlantFlagOnBody =>
                snap.BodiesWithPlantedFlags.Contains(c.TargetBodyId),
            ContractGoalType.RecoverSafelyAfterAltitude =>
                bodyMatch && snap.IsLanded && snap.MaxAltitudeMeters >= c.TargetValueMeters,
            ContractGoalType.TestPartAtAltitude =>
                bodyMatch &&
                snap.AltitudeAslMeters >= c.TargetValueMeters &&
                !string.IsNullOrEmpty(c.RequiredPartId) &&
                snap.ActiveVesselPartIds.Contains(c.RequiredPartId),
            ContractGoalType.ScanCoverage =>
                bodyMatch && snap.ScanCoveragePercentOnBody >= c.TargetValueMeters,
            _ => false
        };
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private sealed class ContractPackDto
    {
        public List<ContractDefinition> Contracts { get; set; } = [];
    }
}
