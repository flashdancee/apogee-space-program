using System.Text.Json;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;

namespace Apogee.SimCore.Celestial;

/// <summary>
/// Container and JSON loader for a complete hierarchical solar system.
/// </summary>
public sealed class SolarSystem
{
    private readonly Dictionary<string, CelestialBody> _bodiesById = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; init; } = "Solis System";
    public CelestialBody RootStar { get; private set; } = null!;
    public CelestialBody Homeworld { get; private set; } = null!;
    public IReadOnlyCollection<CelestialBody> Bodies => _bodiesById.Values;

    public CelestialBody GetBody(string id) =>
        _bodiesById.TryGetValue(id, out var body)
            ? body
            : throw new KeyNotFoundException($"Celestial body '{id}' not found in solar system '{Name}'.");

    public bool TryGetBody(string id, out CelestialBody body) => _bodiesById.TryGetValue(id, out body!);

    public static SolarSystem LoadFromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<SolarSystemDto>(json, JsonOptions)
            ?? throw new InvalidDataException("Failed to deserialize solar system JSON.");

        var system = new SolarSystem { Name = dto.Name ?? "Solis System" };

        // First pass: construct bodies
        foreach (var b in dto.Bodies)
        {
            double mu = b.GravitationalParameter ?? (b.SurfaceGravity * b.RadiusMeters * b.RadiusMeters);
            var atmo = b.Atmosphere is { HasAtmosphere: true }
                ? new AtmosphereModel
                {
                    HasAtmosphere = true,
                    HeightMeters = b.Atmosphere.HeightMeters,
                    SeaLevelPressurePa = b.Atmosphere.SeaLevelPressurePa,
                    SeaLevelTemperatureK = b.Atmosphere.SeaLevelTemperatureK,
                    ScaleHeightMeters = b.Atmosphere.ScaleHeightMeters,
                    MolarMassKgPerMol = b.Atmosphere.MolarMassKgPerMol ?? 0.0289644
                }
                : AtmosphereModel.Vacuum;

            var body = new CelestialBody
            {
                Id = b.Id,
                Name = b.Name,
                ParentId = b.ParentId,
                IsStar = b.IsStar,
                IsHomeworld = b.IsHomeworld,
                RadiusMeters = b.RadiusMeters,
                SurfaceGravity = b.SurfaceGravity,
                GravitationalParameter = mu,
                RotationPeriodSeconds = b.RotationPeriodSeconds,
                InitialRotationDeg = b.InitialRotationDeg,
                Atmosphere = atmo,
                SurfaceColorRgb = b.SurfaceColorRgb ?? [0.4f, 0.5f, 0.4f],
                OceanOrLowlandColorRgb = b.OceanOrLowlandColorRgb ?? [0.1f, 0.25f, 0.5f],
                HighlandColorRgb = b.HighlandColorRgb ?? [0.75f, 0.75f, 0.78f],
                AtmosphereColorRgb = b.AtmosphereColorRgb ?? [0.35f, 0.62f, 1.0f],
                HasOcean = b.HasOcean,
                TerrainHeightScaleMeters = b.TerrainHeightScaleMeters,
                TerrainSeed = b.TerrainSeed,
                ScienceMultiplierSurface = b.ScienceMultiplierSurface ?? 1.0,
                ScienceMultiplierSpaceLow = b.ScienceMultiplierSpaceLow ?? 1.0,
                ScienceMultiplierSpaceHigh = b.ScienceMultiplierSpaceHigh ?? 1.5,
                SpaceHighThresholdMeters = b.SpaceHighThresholdMeters ?? (b.RadiusMeters * 0.4)
            };

            system._bodiesById[body.Id] = body;
            if (body.IsStar) system.RootStar = body;
            if (body.IsHomeworld) system.Homeworld = body;
        }

        // Second pass: link hierarchy, orbital elements, and analytical Sphere of Influence radii
        foreach (var b in dto.Bodies)
        {
            if (string.IsNullOrWhiteSpace(b.ParentId))
                continue;

            var body = system.GetBody(b.Id);
            var parent = system.GetBody(b.ParentId);
            body.Parent = parent;
            parent.Children.Add(body);

            if (b.Orbit is not null)
            {
                body.Orbit = new KeplerElements(
                    SemiMajorAxis: b.Orbit.SemiMajorAxisMeters,
                    Eccentricity: b.Orbit.Eccentricity,
                    Inclination: b.Orbit.InclinationDeg * AstroConstants.DegToRad,
                    LongitudeOfAscendingNode: b.Orbit.LongitudeOfAscendingNodeDeg * AstroConstants.DegToRad,
                    ArgumentOfPeriapsis: b.Orbit.ArgumentOfPeriapsisDeg * AstroConstants.DegToRad,
                    MeanAnomalyAtEpoch: b.Orbit.MeanAnomalyAtEpochDeg * AstroConstants.DegToRad,
                    Epoch: b.Orbit.Epoch,
                    GravitationalParameter: parent.GravitationalParameter);

                // Laplace Sphere of Influence: r_SoI = a * (m / M)^(2/5)
                double soi = b.SphereOfInfluenceMeters
                    ?? (b.Orbit.SemiMajorAxisMeters * System.Math.Pow(body.GravitationalParameter / parent.GravitationalParameter, 0.4));
                body.SphereOfInfluenceRadius = soi;
            }
        }

        if (system.RootStar is null)
            throw new InvalidDataException("Solar system JSON must define a star (isStar: true).");
        if (system.Homeworld is null)
            system.Homeworld = system.RootStar.Children.FirstOrDefault() ?? system.RootStar;

        return system;
    }

    public static SolarSystem LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

    /// <summary>
    /// Creates a built-in default Solis/Aurelia/Selene/Mintaka system for unit tests or fallback.
    /// </summary>
    public static SolarSystem CreateDefaultStarterSystem() => LoadFromJson(DefaultStarterSystemJson);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class SolarSystemDto
    {
        public string? Name { get; set; }
        public List<BodyDto> Bodies { get; set; } = [];
    }

    private sealed class BodyDto
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? ParentId { get; set; }
        public bool IsStar { get; set; }
        public bool IsHomeworld { get; set; }
        public double RadiusMeters { get; set; }
        public double SurfaceGravity { get; set; }
        public double? GravitationalParameter { get; set; }
        public double RotationPeriodSeconds { get; set; } = 21600.0;
        public double InitialRotationDeg { get; set; }
        public double? SphereOfInfluenceMeters { get; set; }
        public AtmosphereDto? Atmosphere { get; set; }
        public OrbitDto? Orbit { get; set; }
        public float[]? SurfaceColorRgb { get; set; }
        public float[]? OceanOrLowlandColorRgb { get; set; }
        public float[]? HighlandColorRgb { get; set; }
        public float[]? AtmosphereColorRgb { get; set; }
        public bool HasOcean { get; set; }
        public double TerrainHeightScaleMeters { get; set; } = 2500.0;
        public int TerrainSeed { get; set; } = 42;
        public double? ScienceMultiplierSurface { get; set; }
        public double? ScienceMultiplierSpaceLow { get; set; }
        public double? ScienceMultiplierSpaceHigh { get; set; }
        public double? SpaceHighThresholdMeters { get; set; }
    }

    private sealed class AtmosphereDto
    {
        public bool HasAtmosphere { get; set; }
        public double HeightMeters { get; set; }
        public double SeaLevelPressurePa { get; set; }
        public double SeaLevelTemperatureK { get; set; }
        public double ScaleHeightMeters { get; set; }
        public double? MolarMassKgPerMol { get; set; }
    }

    private sealed class OrbitDto
    {
        public double SemiMajorAxisMeters { get; set; }
        public double Eccentricity { get; set; }
        public double InclinationDeg { get; set; }
        public double LongitudeOfAscendingNodeDeg { get; set; }
        public double ArgumentOfPeriapsisDeg { get; set; }
        public double MeanAnomalyAtEpochDeg { get; set; }
        public double Epoch { get; set; }
    }

    public const string DefaultStarterSystemJson = """
    {
      "name": "Solis System",
      "bodies": [
        {
          "id": "solis",
          "name": "Solis",
          "isStar": true,
          "radiusMeters": 261600000.0,
          "surfaceGravity": 17.1,
          "gravitationalParameter": 1.1723328e18,
          "rotationPeriodSeconds": 432000.0,
          "surfaceColorRgb": [1.0, 0.94, 0.72],
          "atmosphereColorRgb": [1.0, 0.82, 0.35],
          "terrainHeightScaleMeters": 0.0
        },
        {
          "id": "aurelia",
          "name": "Aurelia",
          "parentId": "solis",
          "isHomeworld": true,
          "radiusMeters": 600000.0,
          "surfaceGravity": 9.81,
          "gravitationalParameter": 3.5316e12,
          "rotationPeriodSeconds": 21600.0,
          "initialRotationDeg": 0.0,
          "hasOcean": true,
          "terrainHeightScaleMeters": 3200.0,
          "terrainSeed": 101,
          "surfaceColorRgb": [0.24, 0.52, 0.28],
          "oceanOrLowlandColorRgb": [0.07, 0.24, 0.54],
          "highlandColorRgb": [0.76, 0.77, 0.80],
          "atmosphereColorRgb": [0.32, 0.62, 1.0],
          "scienceMultiplierSurface": 0.5,
          "scienceMultiplierSpaceLow": 1.0,
          "scienceMultiplierSpaceHigh": 1.5,
          "spaceHighThresholdMeters": 250000.0,
          "atmosphere": {
            "hasAtmosphere": true,
            "heightMeters": 70000.0,
            "seaLevelPressurePa": 101325.0,
            "seaLevelTemperatureK": 288.15,
            "scaleHeightMeters": 5600.0
          },
          "orbit": {
            "semiMajorAxisMeters": 13599840256.0,
            "eccentricity": 0.0,
            "inclinationDeg": 0.0,
            "longitudeOfAscendingNodeDeg": 0.0,
            "argumentOfPeriapsisDeg": 0.0,
            "meanAnomalyAtEpochDeg": 0.0,
            "epoch": 0.0
          }
        },
        {
          "id": "selene",
          "name": "Selene",
          "parentId": "aurelia",
          "radiusMeters": 200000.0,
          "surfaceGravity": 1.63,
          "gravitationalParameter": 6.5138398e10,
          "rotationPeriodSeconds": 138984.38,
          "hasOcean": false,
          "terrainHeightScaleMeters": 4800.0,
          "terrainSeed": 202,
          "surfaceColorRgb": [0.52, 0.53, 0.56],
          "oceanOrLowlandColorRgb": [0.34, 0.35, 0.38],
          "highlandColorRgb": [0.74, 0.74, 0.76],
          "scienceMultiplierSurface": 4.0,
          "scienceMultiplierSpaceLow": 3.0,
          "scienceMultiplierSpaceHigh": 2.0,
          "spaceHighThresholdMeters": 60000.0,
          "orbit": {
            "semiMajorAxisMeters": 12000000.0,
            "eccentricity": 0.0,
            "inclinationDeg": 0.0,
            "longitudeOfAscendingNodeDeg": 0.0,
            "argumentOfPeriapsisDeg": 0.0,
            "meanAnomalyAtEpochDeg": 45.0,
            "epoch": 0.0
          }
        },
        {
          "id": "mintaka",
          "name": "Mintaka",
          "parentId": "aurelia",
          "radiusMeters": 60000.0,
          "surfaceGravity": 0.49,
          "gravitationalParameter": 1.7658e9,
          "rotationPeriodSeconds": 40400.0,
          "hasOcean": false,
          "terrainHeightScaleMeters": 2800.0,
          "terrainSeed": 303,
          "surfaceColorRgb": [0.58, 0.80, 0.74],
          "oceanOrLowlandColorRgb": [0.46, 0.72, 0.68],
          "highlandColorRgb": [0.80, 0.92, 0.89],
          "scienceMultiplierSurface": 5.0,
          "scienceMultiplierSpaceLow": 4.0,
          "scienceMultiplierSpaceHigh": 2.5,
          "spaceHighThresholdMeters": 30000.0,
          "orbit": {
            "semiMajorAxisMeters": 47000000.0,
            "eccentricity": 0.0,
            "inclinationDeg": 6.0,
            "longitudeOfAscendingNodeDeg": 78.0,
            "argumentOfPeriapsisDeg": 38.0,
            "meanAnomalyAtEpochDeg": 120.0,
            "epoch": 0.0
          }
        }
      ]
    }
    """;
}
