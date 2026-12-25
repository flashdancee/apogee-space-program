using Apogee.SimCore.Math;

namespace Apogee.SimCore.Crew;

public enum CrewRole
{
    Pilot,
    Engineer,
    Scientist
}

public sealed class Astronaut
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public required string Name { get; init; }
    public CrewRole Role { get; init; }
    public int ExperienceLevel { get; set; } = 1;
    public int MissionsFlown { get; set; }
    public bool IsOnEva { get; set; }
}

public sealed record PlantedFlag(
    string Id,
    string BodyId,
    string BodyName,
    Vector3d BodyFixedDirection,
    string PlaqueTitle,
    string PlaqueText,
    string AstronautName,
    double PlantedUt);

/// <summary>
/// Manages the astronaut crew roster and persistent surface flags planted during EVA expeditions.
/// </summary>
public sealed class CrewRoster
{
    public List<Astronaut> Crew { get; } =
    [
        new Astronaut { Id = "crew_val", Name = "Valentina Vance", Role = CrewRole.Pilot, ExperienceLevel = 2 },
        new Astronaut { Id = "crew_jeb", Name = "Jebediah Kestrel", Role = CrewRole.Pilot, ExperienceLevel = 2 },
        new Astronaut { Id = "crew_bill", Name = "Billie Chen", Role = CrewRole.Engineer, ExperienceLevel = 1 },
        new Astronaut { Id = "crew_bob", Name = "Bobbie Alvarez", Role = CrewRole.Scientist, ExperienceLevel = 1 }
    ];

    public List<PlantedFlag> PlantedFlags { get; } = [];

    public Astronaut GetActiveCommander() => Crew.First(c => c.Role == CrewRole.Pilot);

    public PlantedFlag PlantFlag(
        string bodyId,
        string bodyName,
        Vector3d bodyFixedDir,
        string plaqueTitle,
        string plaqueText,
        Astronaut astronaut,
        double ut)
    {
        var flag = new PlantedFlag(
            Id: Guid.NewGuid().ToString("N")[..8],
            BodyId: bodyId,
            BodyName: bodyName,
            BodyFixedDirection: bodyFixedDir.Normalized,
            PlaqueTitle: string.IsNullOrWhiteSpace(plaqueTitle) ? $"{bodyName} Expedition" : plaqueTitle,
            PlaqueText: string.IsNullOrWhiteSpace(plaqueText) ? $"Planted by {astronaut.Name}" : plaqueText,
            AstronautName: astronaut.Name,
            PlantedUt: ut);
        PlantedFlags.Add(flag);
        return flag;
    }

    public HashSet<string> GetBodiesWithFlags() =>
        new(PlantedFlags.Select(f => f.BodyId), StringComparer.OrdinalIgnoreCase);
}
