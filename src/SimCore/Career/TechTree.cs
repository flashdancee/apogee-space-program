using System.Text.Json;

namespace Apogee.SimCore.Career;

public sealed class TechNode
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public int Tier { get; init; }
    public double ScienceCost { get; init; }
    public List<string> Prerequisites { get; init; } = [];
    public bool RequireAllPrerequisites { get; init; }
    public List<string> UnlockedPartIds { get; init; } = [];
}

/// <summary>
/// KSP-authentic branching R&amp;D Technology Tree:
/// - Starts with only the 'Start' node unlocked in Career &amp; Science modes
/// - Enforces prerequisite graph and R&amp;D Facility Level maximum node Science cap
/// - Supports persistent save/restore of unlocked node IDs
/// </summary>
public sealed class TechTree
{
    private readonly Dictionary<string, TechNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unlockedNodeIds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<TechNode> Nodes => _nodes.Values;
    public IReadOnlyCollection<string> UnlockedNodeIds => _unlockedNodeIds;

    public static TechTree LoadFromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<TechTreeDto>(json, JsonOpts)
            ?? throw new InvalidDataException("Invalid tech tree JSON.");
        var tree = new TechTree();
        foreach (var n in dto.Nodes)
        {
            tree._nodes[n.Id] = n;
            if (n.ScienceCost <= 0.0 && n.Prerequisites.Count == 0)
                tree._unlockedNodeIds.Add(n.Id);
        }
        return tree;
    }

    public static TechTree LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

    public void RestoreUnlockedNodes(IEnumerable<string> unlockedIds)
    {
        _unlockedNodeIds.Clear();
        foreach (var n in _nodes.Values.Where(n => n.ScienceCost <= 0.0 && n.Prerequisites.Count == 0))
            _unlockedNodeIds.Add(n.Id);
        foreach (string id in unlockedIds)
        {
            if (_nodes.ContainsKey(id))
                _unlockedNodeIds.Add(id);
        }
    }

    public bool IsNodeUnlocked(string nodeId) => _unlockedNodeIds.Contains(nodeId);

    public bool ArePrerequisitesMet(TechNode node)
    {
        if (node.Prerequisites.Count == 0)
            return true;
        return node.RequireAllPrerequisites
            ? node.Prerequisites.All(p => _unlockedNodeIds.Contains(p))
            : node.Prerequisites.Any(p => _unlockedNodeIds.Contains(p));
    }

    public bool CanUnlockNode(string nodeId, double availableScience, double maxAllowedCostByRdFacility = double.PositiveInfinity)
    {
        if (!_nodes.TryGetValue(nodeId, out var node))
            return false;
        if (_unlockedNodeIds.Contains(nodeId))
            return false;
        if (node.ScienceCost > maxAllowedCostByRdFacility + 1e-6)
            return false;
        if (availableScience + 1e-6 < node.ScienceCost)
            return false;
        return ArePrerequisitesMet(node);
    }

    public bool TryUnlockNode(string nodeId, ref double availableScience, double maxAllowedCostByRdFacility = double.PositiveInfinity)
    {
        if (!CanUnlockNode(nodeId, availableScience, maxAllowedCostByRdFacility))
            return false;
        var node = _nodes[nodeId];
        availableScience = System.Math.Max(0.0, availableScience - node.ScienceCost);
        _unlockedNodeIds.Add(nodeId);
        return true;
    }

    public bool IsPartUnlocked(string partId, bool sandboxMode)
    {
        if (sandboxMode)
            return true;

        bool governedByTree = _nodes.Values.Any(n => n.UnlockedPartIds.Contains(partId, StringComparer.OrdinalIgnoreCase));
        if (!governedByTree)
            return true;

        return _unlockedNodeIds.Any(nid =>
            _nodes.TryGetValue(nid, out var node) &&
            node.UnlockedPartIds.Contains(partId, StringComparer.OrdinalIgnoreCase));
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class TechTreeDto
    {
        public List<TechNode> Nodes { get; set; } = [];
    }
}
