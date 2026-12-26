using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apogee.SimCore.Vessel;

public sealed class EngineSpec
{
    public double MaxThrustVacuumKN { get; init; }
    public double IspSeaLevel { get; init; }
    public double IspVacuum { get; init; }
    public double GimbalRangeDeg { get; init; }
    public bool Throttleable { get; init; } = true;
    public string PropellantType { get; init; } = "LiquidBipropellant";
    public bool RequiresIntakeAir { get; init; }
    public double MaxOperatingMach { get; init; } = 3.2;

    /// <summary>
    /// Interpolates Isp linearly with atmospheric pressure (0 atm = vacuum, >=1 atm = sea level).
    /// </summary>
    public double GetIspAtPressure(double pressureAtm)
    {
        double t = System.Math.Clamp(pressureAtm, 0.0, 1.0);
        return IspVacuum + (IspSeaLevel - IspVacuum) * t;
    }

    /// <summary>
    /// Thrust scales proportionally with Isp/IspVac at constant mass flow rate (authentic rocket nozzle behavior),
    /// or scales with atmospheric air density and Mach curve for air-breathing jet engines.
    /// </summary>
    public double GetThrustNewtonsAtPressure(double pressureAtm, double mach = 0.0)
    {
        if (RequiresIntakeAir)
        {
            if (pressureAtm < 0.03)
                return 0.0; // Flameout in thin upper atmosphere
            double densityFactor = System.Math.Pow(System.Math.Clamp(pressureAtm, 0.0, 1.2), 0.72);
            double machFactor = mach < MaxOperatingMach
                ? 1.0 + 0.45 * System.Math.Sin(System.Math.PI * System.Math.Clamp(mach / MaxOperatingMach, 0.0, 1.0))
                : System.Math.Max(0.0, 1.0 - (mach - MaxOperatingMach) * 0.8);
            return MaxThrustVacuumKN * 1000.0 * densityFactor * machFactor;
        }

        if (IspVacuum <= 1.0)
            return MaxThrustVacuumKN * 1000.0;
        double isp = GetIspAtPressure(pressureAtm);
        return MaxThrustVacuumKN * 1000.0 * (isp / IspVacuum);
    }

    /// <summary>
    /// Propellant mass flow rate in kg/s at full throttle.
    /// </summary>
    public double GetFullThrottleMassFlowKgPerSec()
    {
        double refIsp = RequiresIntakeAir ? System.Math.Max(100.0, IspSeaLevel) : IspVacuum;
        if (refIsp <= 1.0)
            return 0.0;
        return (MaxThrustVacuumKN * 1000.0) / (refIsp * Math.AstroConstants.StandardGravity);
    }
}

public sealed class RcsSpec
{
    public double ThrustNewtons { get; init; } = 1500.0;
    public double IspVacuum { get; init; } = 240.0;
    public string PropellantResource { get; init; } = "MonoPropellant";
    public bool AllowsTranslation { get; init; } = true;
    public bool AllowsRotation { get; init; } = true;
}

public sealed class DockingPortSpec
{
    public string PortSize { get; init; } = "1.25m";
    public double CaptureRangeMeters { get; init; } = 3.5;
    public double HardDockDistanceMeters { get; init; } = 0.75;
    public double MaxCaptureSpeedMs { get; init; } = 2.5;
    public double MaxAlignmentAngleDeg { get; init; } = 24.0;
    public double MagnetForceNewtons { get; init; } = 1400.0;
}

public sealed class WingSpec
{
    public double WingAreaM2 { get; init; } = 3.6;
    public double LiftSlope { get; init; } = 4.8;
    public double StallAngleDeg { get; init; } = 24.0;
    public double AspectRatio { get; init; } = 4.2;
    public bool IsControlSurface { get; init; }
    public double ControlTorqueNm { get; init; }
}

public sealed class AirIntakeSpec
{
    public double IntakeAreaM2 { get; init; } = 0.28;
    public double MaxAirRateKgPerSec { get; init; } = 18.0;
}

public sealed class DecouplerSpec
{
    public double EjectionForceKN { get; init; }
    public bool IsRadial { get; init; }
    public bool BlocksFuelCrossfeed { get; init; } = true;
}

public sealed class HeatShieldSpec
{
    public double FluxReductionFactor { get; init; } = 0.90;
    public double AblationTempK { get; init; } = 550.0;
    public double PyrolysisLossRate { get; init; } = 0.00018;
}

public sealed class ParachuteSpec
{
    public double SemiDeployedAreaM2 { get; init; } = 28.0;
    public double FullyDeployedAreaM2 { get; init; } = 260.0;
    public double MinDeployPressureAtm { get; init; } = 0.04;
    public double FullDeployAltitudeAglM { get; init; } = 600.0;
    public double MaxSafeDeploySpeedMs { get; init; } = 320.0;
}

/// <summary>
/// Data-driven blueprint for a rocket or spaceplane part loaded from JSON under data/parts/.
/// </summary>
public sealed class PartDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Category { get; init; } = "Structural";
    public string Description { get; init; } = "";
    public string Shape { get; init; } = "Cylinder";

    public double RadiusMeters { get; init; } = 0.625;
    public double TopRadiusMeters { get; init; } = 0.625;
    public double HeightMeters { get; init; } = 1.0;

    public float[] ColorRgb { get; init; } = [0.85f, 0.85f, 0.88f];
    public float[] AccentColorRgb { get; init; } = [0.25f, 0.30f, 0.38f];

    public double DryMassKg { get; init; } = 100.0;
    public double CostFunds { get; init; } = 600.0;
    public double MaxTempK { get; init; } = 2000.0;
    public double CrashToleranceMs { get; init; } = 10.0;
    public double DragCoefficient { get; init; } = 0.24;
    public double LiftAreaM2 { get; init; }

    public bool CanSurfaceAttach { get; init; }
    public bool HasTopNode { get; init; } = true;
    public bool HasBottomNode { get; init; } = true;

    public int CrewCapacity { get; init; }
    public double ReactionWheelTorqueNm { get; init; }
    public double SolarPowerPerSec { get; init; }
    public double ScienceBaseValue { get; init; }
    public string? ExperimentId { get; init; }
    public string? ScannerType { get; init; }
    public bool IsScienceLab { get; init; }
    public bool IsAntenna { get; init; }
    public bool IsLandingLeg { get; init; }
    public bool IsLandingGear { get; init; }

    public Dictionary<string, double> Resources { get; init; } = [];
    public EngineSpec? Engine { get; init; }
    public DecouplerSpec? Decoupler { get; init; }
    public HeatShieldSpec? HeatShield { get; init; }
    public ParachuteSpec? Parachute { get; init; }
    public RcsSpec? Rcs { get; init; }
    public DockingPortSpec? DockingPort { get; init; }
    public WingSpec? Wing { get; init; }
    public AirIntakeSpec? AirIntake { get; init; }

    [JsonIgnore]
    public double ParachuteAreaM2 => Parachute?.FullyDeployedAreaM2 ?? 0.0;

    [JsonIgnore]
    public double CrossSectionAreaM2 => System.Math.PI * RadiusMeters * RadiusMeters;

    [JsonIgnore]
    public double ResourceMassKg => Resources.Sum(kv => ResourceDensityKgPerUnit(kv.Key) * kv.Value);

    [JsonIgnore]
    public double WetMassKg => DryMassKg + ResourceMassKg;

    public static double ResourceDensityKgPerUnit(string resourceName) => resourceName switch
    {
        "ElectricCharge" => 0.0,
        _ => 1.0 // LiquidFuel, Oxidizer, SolidFuel, Ablator stored directly in kg units for transparent math
    };
}

/// <summary>
/// Moddable registry of all PartDefinitions loaded from JSON files.
/// </summary>
public sealed class PartRegistry
{
    private readonly Dictionary<string, PartDefinition> _parts = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<PartDefinition> All => _parts.Values;

    public PartDefinition Get(string partId) =>
        _parts.TryGetValue(partId, out var def)
            ? def
            : throw new KeyNotFoundException($"Part '{partId}' is not registered in PartRegistry.");

    public bool TryGet(string partId, out PartDefinition def) => _parts.TryGetValue(partId, out def!);

    public IEnumerable<PartDefinition> ByCategory(string category) =>
        _parts.Values.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase));

    public void Register(PartDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Id))
            throw new ArgumentException("PartDefinition.Id cannot be empty.");
        _parts[definition.Id] = definition;
    }

    public void LoadFromJson(string json)
    {
        var pack = JsonSerializer.Deserialize<PartPackDto>(json, JsonOptions)
            ?? throw new InvalidDataException("Failed to deserialize part pack JSON.");
        foreach (var part in pack.Parts)
            Register(part);
    }

    public static PartRegistry LoadFromDirectory(string directoryPath)
    {
        var registry = new PartRegistry();
        if (!Directory.Exists(directoryPath))
            return registry;

        foreach (string file in Directory.EnumerateFiles(directoryPath, "*.json", SearchOption.AllDirectories).OrderBy(f => f))
        {
            registry.LoadFromJson(File.ReadAllText(file));
        }
        return registry;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class PartPackDto
    {
        public int Version { get; set; } = 1;
        public List<PartDefinition> Parts { get; set; } = [];
    }
}
