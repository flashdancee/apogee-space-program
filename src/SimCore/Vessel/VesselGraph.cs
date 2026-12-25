using System.Text.Json;
using Apogee.SimCore.Math;

namespace Apogee.SimCore.Vessel;

public enum AttachmentMode
{
    Root,
    StackBottom,
    StackTop,
    Radial
}

public enum ParachuteState
{
    Stowed,
    Armed,
    SemiDeployed,
    FullyDeployed
}

/// <summary>
/// Runtime instance of a part inside a VesselGraph (VAB or active flight).
/// </summary>
public sealed class PartInstance
{
    public string InstanceId { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string PartId { get; init; } = "";
    public PartDefinition Definition { get; }

    public string? ParentInstanceId { get; set; }
    public AttachmentMode AttachmentMode { get; set; } = AttachmentMode.Root;

    /// <summary>
    /// Position in vessel-local space (+Y = rocket nose up).
    /// </summary>
    public Vector3d LocalPosition { get; set; }
    public Quaterniond LocalRotation { get; set; } = Quaterniond.Identity;

    /// <summary>
    /// Higher stage index activates earlier (KSP convention: Stage 2 -> Stage 1 -> Stage 0).
    /// </summary>
    public int StageIndex { get; set; }
    public int SymmetryGroupId { get; set; }

    public Dictionary<string, double> Resources { get; } = new(StringComparer.OrdinalIgnoreCase);

    // Live flight state
    public double TemperatureK { get; set; } = 288.0;
    public bool IsEngineActive { get; set; }
    public bool IsDecoupled { get; set; }
    public ParachuteState ParachuteState { get; set; } = ParachuteState.Stowed;
    public double ParachuteDeployFraction { get; set; }
    public bool LandingLegsDeployed { get; set; }
    public double CurrentThrottleFraction { get; set; }

    public PartInstance(PartDefinition definition, string? instanceId = null)
    {
        Definition = definition;
        PartId = definition.Id;
        if (!string.IsNullOrWhiteSpace(instanceId))
            InstanceId = instanceId;

        foreach (var (res, amount) in definition.Resources)
            Resources[res] = amount;
    }

    public double GetResource(string name) => Resources.TryGetValue(name, out double val) ? val : 0.0;

    public double GetMaxResource(string name) =>
        Definition.Resources.TryGetValue(name, out double max) ? max : 0.0;

    public double CurrentResourceMassKg =>
        Resources.Sum(kv => PartDefinition.ResourceDensityKgPerUnit(kv.Key) * kv.Value);

    public double TotalMassKg => Definition.DryMassKg + CurrentResourceMassKg;

    public PartInstance Clone()
    {
        var copy = new PartInstance(Definition, InstanceId)
        {
            ParentInstanceId = ParentInstanceId,
            AttachmentMode = AttachmentMode,
            LocalPosition = LocalPosition,
            LocalRotation = LocalRotation,
            StageIndex = StageIndex,
            SymmetryGroupId = SymmetryGroupId,
            TemperatureK = TemperatureK,
            IsEngineActive = IsEngineActive,
            IsDecoupled = IsDecoupled,
            ParachuteState = ParachuteState,
            ParachuteDeployFraction = ParachuteDeployFraction,
            LandingLegsDeployed = LandingLegsDeployed,
            CurrentThrottleFraction = CurrentThrottleFraction
        };
        copy.Resources.Clear();
        foreach (var (k, v) in Resources)
            copy.Resources[k] = v;
        return copy;
    }
}

/// <summary>
/// Tree-structured rocket part graph supporting stack/radial attachment, fuel crossfeed isolation,
/// stage activation, clean stage decoupling into independent vessels, and JSON craft serialization.
/// </summary>
public sealed class VesselGraph
{
    private readonly Dictionary<string, PartInstance> _partsById = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; set; } = "Untitled Spacecraft";
    public string? RootPartId { get; private set; }
    public IReadOnlyCollection<PartInstance> Parts => _partsById.Values;
    public int PartCount => _partsById.Count;

    public PartInstance? RootPart =>
        RootPartId is not null && _partsById.TryGetValue(RootPartId, out var p) ? p : null;

    public bool TryGetPart(string instanceId, out PartInstance part) =>
        _partsById.TryGetValue(instanceId, out part!);

    public PartInstance GetPart(string instanceId) => _partsById[instanceId];

    public IEnumerable<PartInstance> GetChildren(string parentId) =>
        _partsById.Values.Where(p => string.Equals(p.ParentInstanceId, parentId, StringComparison.OrdinalIgnoreCase));

    public void AddPart(PartInstance part)
    {
        if (RootPartId is null || part.ParentInstanceId is null)
        {
            part.ParentInstanceId = null;
            part.AttachmentMode = AttachmentMode.Root;
            RootPartId = part.InstanceId;
        }
        _partsById[part.InstanceId] = part;
    }

    /// <summary>
    /// Attaches a new part directly below a parent part using exact node height spacing.
    /// </summary>
    public PartInstance AttachStackBelow(PartInstance parent, PartDefinition childDef, int stageIndex = 0)
    {
        double dy = -(parent.Definition.HeightMeters * 0.5 + childDef.HeightMeters * 0.5);
        var child = new PartInstance(childDef)
        {
            ParentInstanceId = parent.InstanceId,
            AttachmentMode = AttachmentMode.StackBottom,
            LocalPosition = parent.LocalPosition + new Vector3d(0.0, dy, 0.0),
            LocalRotation = Quaterniond.Identity,
            StageIndex = stageIndex
        };
        AddPart(child);
        return child;
    }

    /// <summary>
    /// Attaches a new part directly above a parent part using exact node height spacing.
    /// </summary>
    public PartInstance AttachStackAbove(PartInstance parent, PartDefinition childDef, int stageIndex = 0)
    {
        double dy = parent.Definition.HeightMeters * 0.5 + childDef.HeightMeters * 0.5;
        var child = new PartInstance(childDef)
        {
            ParentInstanceId = parent.InstanceId,
            AttachmentMode = AttachmentMode.StackTop,
            LocalPosition = parent.LocalPosition + new Vector3d(0.0, dy, 0.0),
            LocalRotation = Quaterniond.Identity,
            StageIndex = stageIndex
        };
        AddPart(child);
        return child;
    }

    /// <summary>
    /// Attaches 1..N radial symmetry parts around the parent's vertical axis at angle offset and height offset.
    /// </summary>
    public List<PartInstance> AttachRadialSymmetry(
        PartInstance parent,
        PartDefinition childDef,
        int symmetryCount,
        double verticalOffsetMeters = 0.0,
        double baseAngleRad = 0.0,
        int stageIndex = 0)
    {
        symmetryCount = System.Math.Clamp(symmetryCount, 1, 8);
        int symGroup = Random.Shared.Next(1000, 999_999);
        var created = new List<PartInstance>(symmetryCount);

        double radialDist = parent.Definition.RadiusMeters + childDef.RadiusMeters * 0.85;
        for (int i = 0; i < symmetryCount; i++)
        {
            double angle = baseAngleRad + AstroConstants.TwoPi * i / symmetryCount;
            Vector3d offset = new(
                System.Math.Cos(angle) * radialDist,
                verticalOffsetMeters,
                System.Math.Sin(angle) * radialDist);

            // Rotate outward so fins/legs face radially away from core
            Quaterniond rot = Quaterniond.FromAxisAngle(Vector3d.UnitY, -angle);

            var child = new PartInstance(childDef)
            {
                ParentInstanceId = parent.InstanceId,
                AttachmentMode = AttachmentMode.Radial,
                LocalPosition = parent.LocalPosition + offset,
                LocalRotation = rot,
                StageIndex = stageIndex,
                SymmetryGroupId = symmetryCount > 1 ? symGroup : 0
            };
            AddPart(child);
            created.Add(child);
        }

        return created;
    }

    public List<PartInstance> RemoveSubtree(string partId)
    {
        var removed = new List<PartInstance>();
        if (!_partsById.ContainsKey(partId))
            return removed;

        var queue = new Queue<string>();
        queue.Enqueue(partId);
        while (queue.Count > 0)
        {
            string id = queue.Dequeue();
            if (!_partsById.Remove(id, out var part))
                continue;
            removed.Add(part);
            foreach (var child in GetChildren(id).ToList())
                queue.Enqueue(child.InstanceId);
        }

        if (string.Equals(RootPartId, partId, StringComparison.OrdinalIgnoreCase))
            RootPartId = _partsById.Keys.FirstOrDefault();

        return removed;
    }

    public int MaxStageIndex => _partsById.Count == 0 ? 0 : _partsById.Values.Max(p => p.StageIndex);

    /// <summary>
    /// Returns all parts reachable from startPartId without traversing across any crossfeed-blocking decoupler.
    /// </summary>
    public List<PartInstance> GetFuelConnectedParts(PartInstance startPart)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<PartInstance>();
        var queue = new Queue<PartInstance>();

        queue.Enqueue(startPart);
        visited.Add(startPart.InstanceId);

        // Precompute adjacency list for O(V) traversal
        var childrenMap = new Dictionary<string, List<PartInstance>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _partsById.Values)
        {
            if (p.ParentInstanceId is not null)
            {
                if (!childrenMap.TryGetValue(p.ParentInstanceId, out var list))
                {
                    list = [];
                    childrenMap[p.ParentInstanceId] = list;
                }
                list.Add(p);
            }
        }

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            result.Add(cur);

            // Traverse to parent if neither edge endpoint blocks crossfeed
            if (cur.ParentInstanceId is not null &&
                _partsById.TryGetValue(cur.ParentInstanceId, out var parent) &&
                !visited.Contains(parent.InstanceId))
            {
                bool blocked = (cur.Definition.Decoupler?.BlocksFuelCrossfeed ?? false)
                            || (parent.Definition.Decoupler?.BlocksFuelCrossfeed ?? false);
                if (!blocked)
                {
                    visited.Add(parent.InstanceId);
                    queue.Enqueue(parent);
                }
            }

            if (childrenMap.TryGetValue(cur.InstanceId, out var children))
            {
                foreach (var child in children)
                {
                    if (visited.Contains(child.InstanceId))
                        continue;
                    bool blocked = (cur.Definition.Decoupler?.BlocksFuelCrossfeed ?? false)
                                || (child.Definition.Decoupler?.BlocksFuelCrossfeed ?? false);
                    if (!blocked)
                    {
                        visited.Add(child.InstanceId);
                        queue.Enqueue(child);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Consumes propellant required by an active engine for dt seconds. Returns true if full fuel was available.
    /// </summary>
    public bool TryConsumeEnginePropellant(PartInstance enginePart, double throttle, double dt, out double actualThrottleFraction)
    {
        actualThrottleFraction = 0.0;
        var spec = enginePart.Definition.Engine;
        if (spec is null || !enginePart.IsEngineActive || dt <= 0.0)
            return false;

        double effectiveThrottle = spec.Throttleable ? System.Math.Clamp(throttle, 0.0, 1.0) : 1.0;
        if (effectiveThrottle <= 1e-4)
            return false;

        double requiredMass = spec.GetFullThrottleMassFlowKgPerSec() * effectiveThrottle * dt;
        if (requiredMass <= 0.0)
            return false;

        if (string.Equals(spec.PropellantType, "SolidFuel", StringComparison.OrdinalIgnoreCase))
        {
            double avail = enginePart.GetResource("SolidFuel");
            if (avail <= 1e-6)
                return false;

            double drawn = System.Math.Min(avail, requiredMass);
            enginePart.Resources["SolidFuel"] = avail - drawn;
            actualThrottleFraction = effectiveThrottle * (drawn / requiredMass);
            return actualThrottleFraction > 1e-4;
        }

        // Liquid bipropellant (45% LiquidFuel, 55% Oxidizer by mass)
        double reqLf = requiredMass * 0.45;
        double reqOx = requiredMass * 0.55;

        var connected = GetFuelConnectedParts(enginePart);
        var lfTanks = connected.Where(p => p.GetResource("LiquidFuel") > 1e-6).ToList();
        var oxTanks = connected.Where(p => p.GetResource("Oxidizer") > 1e-6).ToList();

        double totalLf = lfTanks.Sum(t => t.GetResource("LiquidFuel"));
        double totalOx = oxTanks.Sum(t => t.GetResource("Oxidizer"));

        if (totalLf <= 1e-6 || totalOx <= 1e-6)
            return false;

        double ratio = System.Math.Min(1.0, System.Math.Min(totalLf / reqLf, totalOx / reqOx));
        double drawLf = reqLf * ratio;
        double drawOx = reqOx * ratio;

        DrainProportional(lfTanks, "LiquidFuel", drawLf, totalLf);
        DrainProportional(oxTanks, "Oxidizer", drawOx, totalOx);

        actualThrottleFraction = effectiveThrottle * ratio;
        return actualThrottleFraction > 1e-4;
    }

    private static void DrainProportional(List<PartInstance> tanks, string resource, double amount, double totalAvailable)
    {
        if (totalAvailable <= 1e-9) return;
        foreach (var t in tanks)
        {
            double cur = t.GetResource(resource);
            double share = amount * (cur / totalAvailable);
            t.Resources[resource] = System.Math.Max(0.0, cur - share);
        }
    }

    /// <summary>
    /// Fires all engines, parachutes, and decouplers assigned to stageIndex.
    /// Returns any detached debris/booster VesselGraphs along with their separation impulse vectors (local frame).
    /// </summary>
    public List<(VesselGraph DetachedVessel, Vector3d LocalEjectionImpulse)> ActivateStage(int stageIndex)
    {
        var stagedParts = _partsById.Values.Where(p => p.StageIndex == stageIndex).ToList();
        var detachedList = new List<(VesselGraph, Vector3d)>();

        // 1. Activate engines and arm parachutes in this stage
        foreach (var part in stagedParts)
        {
            if (part.Definition.Engine is not null)
                part.IsEngineActive = true;

            if (part.Definition.Parachute is not null && part.ParachuteState == ParachuteState.Stowed)
                part.ParachuteState = ParachuteState.Armed;
        }

        // 2. Fire decouplers in this stage, cleanly splitting child subtrees into independent vessels
        var decouplers = stagedParts.Where(p => p.Definition.Decoupler is not null && !p.IsDecoupled).ToList();
        foreach (var dec in decouplers)
        {
            if (!_partsById.ContainsKey(dec.InstanceId))
                continue;

            dec.IsDecoupled = true;
            var spec = dec.Definition.Decoupler!;

            // For stack decouplers, detach the children below the decoupler (and the decoupler itself stays or falls with lower stage)
            // Detaching the decoupler + its subtree separates the lower booster cleanly while preserving the command pod!
            bool detachSelf = !string.Equals(dec.InstanceId, RootPartId, StringComparison.OrdinalIgnoreCase);
            var targetsToDetach = detachSelf
                ? [dec]
                : GetChildren(dec.InstanceId).ToList();

            foreach (var rootDetached in targetsToDetach)
            {
                if (!_partsById.ContainsKey(rootDetached.InstanceId))
                    continue;

                Vector3d ejectionDir = spec.IsRadial
                    ? new Vector3d(rootDetached.LocalPosition.X, 0.0, rootDetached.LocalPosition.Z).Normalized
                    : new Vector3d(0.0, -1.0, 0.0);
                if (ejectionDir.LengthSquared < 0.5)
                    ejectionDir = new Vector3d(0.0, -1.0, 0.0);

                var removedParts = RemoveSubtree(rootDetached.InstanceId);
                if (removedParts.Count == 0)
                    continue;

                var debris = new VesselGraph { Name = $"{Name} Stage {stageIndex} Debris" };
                foreach (var rp in removedParts)
                {
                    if (string.Equals(rp.InstanceId, rootDetached.InstanceId, StringComparison.OrdinalIgnoreCase))
                        rp.ParentInstanceId = null;
                    debris.AddPart(rp);
                }

                detachedList.Add((debris, ejectionDir * (spec.EjectionForceKN * 1000.0 * 0.08)));
            }
        }

        return detachedList;
    }

    public VesselGraph Clone()
    {
        var clone = new VesselGraph { Name = Name };
        // Ensure root is inserted first
        if (RootPart is not null)
            clone.AddPart(RootPart.Clone());
        foreach (var p in _partsById.Values)
        {
            if (!string.Equals(p.InstanceId, RootPartId, StringComparison.OrdinalIgnoreCase))
                clone.AddPart(p.Clone());
        }
        return clone;
    }

    public bool HasCommandControl =>
        _partsById.Values.Any(p => p.Definition.CrewCapacity > 0 || p.Definition.Category == "Command");

    public bool HasScienceBay =>
        _partsById.Values.Any(p => p.Definition.ScienceBaseValue > 0.0);

    public string SerializeToJson()
    {
        var dto = new CraftBlueprintDto
        {
            Name = Name,
            RootPartId = RootPartId ?? "",
            Parts = _partsById.Values.Select(p => new SavedPartDto
            {
                InstanceId = p.InstanceId,
                PartId = p.PartId,
                ParentInstanceId = p.ParentInstanceId,
                AttachmentMode = p.AttachmentMode.ToString(),
                Position = [p.LocalPosition.X, p.LocalPosition.Y, p.LocalPosition.Z],
                Rotation = [p.LocalRotation.X, p.LocalRotation.Y, p.LocalRotation.Z, p.LocalRotation.W],
                StageIndex = p.StageIndex,
                SymmetryGroupId = p.SymmetryGroupId
            }).ToList()
        };
        return JsonSerializer.Serialize(dto, PrettyJson);
    }

    public static VesselGraph DeserializeFromJson(string json, PartRegistry registry)
    {
        var dto = JsonSerializer.Deserialize<CraftBlueprintDto>(json, PrettyJson)
            ?? throw new InvalidDataException("Invalid craft blueprint JSON.");

        var graph = new VesselGraph { Name = dto.Name };
        // Insert root first so ParentInstanceId invariants hold
        var ordered = dto.Parts.OrderBy(p => p.ParentInstanceId is null ? 0 : 1);
        foreach (var sp in ordered)
        {
            var def = registry.Get(sp.PartId);
            var inst = new PartInstance(def, sp.InstanceId)
            {
                ParentInstanceId = sp.ParentInstanceId,
                AttachmentMode = Enum.TryParse<AttachmentMode>(sp.AttachmentMode, out var m) ? m : AttachmentMode.StackBottom,
                LocalPosition = sp.Position.Length >= 3 ? new Vector3d(sp.Position[0], sp.Position[1], sp.Position[2]) : Vector3d.Zero,
                LocalRotation = sp.Rotation.Length >= 4 ? new Quaterniond(sp.Rotation[0], sp.Rotation[1], sp.Rotation[2], sp.Rotation[3]).Normalized : Quaterniond.Identity,
                StageIndex = sp.StageIndex,
                SymmetryGroupId = sp.SymmetryGroupId
            };
            graph.AddPart(inst);
        }
        return graph;
    }

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class CraftBlueprintDto
    {
        public string Name { get; set; } = "Untitled";
        public string RootPartId { get; set; } = "";
        public List<SavedPartDto> Parts { get; set; } = [];
    }

    private sealed class SavedPartDto
    {
        public string InstanceId { get; set; } = "";
        public string PartId { get; set; } = "";
        public string? ParentInstanceId { get; set; }
        public string AttachmentMode { get; set; } = "StackBottom";
        public double[] Position { get; set; } = [0, 0, 0];
        public double[] Rotation { get; set; } = [0, 0, 0, 1];
        public int StageIndex { get; set; }
        public int SymmetryGroupId { get; set; }
    }
}
