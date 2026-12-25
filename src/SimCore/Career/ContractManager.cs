using System.Text.Json;

namespace Apogee.SimCore.Career;

public enum ContractGoalType
{
    ReachAltitude,
    AchieveOrbit,
    EnterBodySoI,
    DockWithVessel,
    PlantFlagOnBody,
    RecoverSafelyAfterAltitude
}

public sealed class ContractDefinition
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public ContractGoalType GoalType { get; init; }
    public string TargetBodyId { get; init; } = "aurelia";
    public double TargetValueMeters { get; init; }
    public double RewardFunds { get; init; }
    public double RewardScience { get; init; }
    public string? PrerequisiteContractId { get; init; }
}

public readonly record struct FlightContractSnapshot(
    string CurrentBodyId,
    double AltitudeAslMeters,
    double PeriapsisAltitudeMeters,
    double ApoapsisAltitudeMeters,
    bool IsHyperbolic,
    bool IsLanded,
    double MaxAltitudeMeters,
    bool HasDockedThisMission,
    IReadOnlySet<string> BodiesWithPlantedFlags);

/// <summary>
/// Tracks available, accepted, and completed Career contracts, auto-verifying goals from live flight telemetry
/// and paying out Funds and Science rewards.
/// </summary>
public sealed class ContractManager
{
    private readonly List<ContractDefinition> _allContracts = [];
    private readonly HashSet<string> _acceptedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _completedIds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ContractDefinition> AllContracts => _allContracts;
    public IEnumerable<ContractDefinition> ActiveContracts => _allContracts.Where(c => _acceptedIds.Contains(c.Id) && !_completedIds.Contains(c.Id));
    public IEnumerable<ContractDefinition> CompletedContracts => _allContracts.Where(c => _completedIds.Contains(c.Id));
    public IEnumerable<ContractDefinition> AvailableContracts => _allContracts.Where(c =>
        !_acceptedIds.Contains(c.Id) &&
        !_completedIds.Contains(c.Id) &&
        (string.IsNullOrEmpty(c.PrerequisiteContractId) || _completedIds.Contains(c.PrerequisiteContractId)));

    public static ContractManager LoadFromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<ContractPackDto>(json, JsonOpts)
            ?? throw new InvalidDataException("Invalid contracts JSON.");
        var mgr = new ContractManager();
        mgr._allContracts.AddRange(dto.Contracts);
        // Auto-accept starter contracts with no prerequisites so new players immediately see live objectives
        foreach (var c in mgr._allContracts.Where(c => string.IsNullOrEmpty(c.PrerequisiteContractId)))
            mgr._acceptedIds.Add(c.Id);
        return mgr;
    }

    public static ContractManager LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

    public bool AcceptContract(string contractId)
    {
        var def = _allContracts.FirstOrDefault(c => string.Equals(c.Id, contractId, StringComparison.OrdinalIgnoreCase));
        if (def is null || _completedIds.Contains(def.Id))
            return false;
        return _acceptedIds.Add(def.Id);
    }

    /// <summary>
    /// Evaluates active contracts against the current flight snapshot and returns newly completed contracts.
    /// </summary>
    public List<ContractDefinition> EvaluateFlight(FlightContractSnapshot snap)
    {
        var newlyCompleted = new List<ContractDefinition>();
        foreach (var c in ActiveContracts.ToList())
        {
            if (IsGoalSatisfied(c, snap))
            {
                _completedIds.Add(c.Id);
                newlyCompleted.Add(c);
            }
        }

        // Auto-accept unlocked follow-up contracts for smooth career pacing
        foreach (var avail in AvailableContracts.ToList())
            _acceptedIds.Add(avail.Id);

        return newlyCompleted;
    }

    private static bool IsGoalSatisfied(ContractDefinition c, FlightContractSnapshot snap)
    {
        bool bodyMatch = string.Equals(snap.CurrentBodyId, c.TargetBodyId, StringComparison.OrdinalIgnoreCase);
        return c.GoalType switch
        {
            ContractGoalType.ReachAltitude =>
                bodyMatch && snap.AltitudeAslMeters >= c.TargetValueMeters,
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
