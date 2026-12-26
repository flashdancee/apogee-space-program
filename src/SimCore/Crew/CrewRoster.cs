using Apogee.SimCore.Math;

namespace Apogee.SimCore.Crew;

public enum CrewRole
{
    Pilot,
    Engineer,
    Scientist
}

public sealed record AstronautRibbon(
    string Id,
    string Title,
    string BadgeCode,
    string ColorHex,
    string BodyId,
    double EarnedUt);

public sealed class Astronaut
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public required string Name { get; init; }
    public CrewRole Role { get; init; }
    public int ExperienceLevel { get; set; } = 1;
    public int MissionsFlown { get; set; }
    public double TotalFlightSeconds { get; set; }
    public int EvaCount { get; set; }
    public double MaxGLoadSurvived { get; set; }
    public bool IsOnEva { get; set; }
    public List<AstronautRibbon> Ribbons { get; } = [];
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
/// Manages the astronaut crew roster, Final Frontier service ribbons &amp; Hall of Fame records,
/// and persistent surface flags planted during EVA expeditions.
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

    public bool AwardRibbon(Astronaut astronaut, string id, string title, string badgeCode, string colorHex, string bodyId, double ut)
    {
        if (astronaut.Ribbons.Any(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)))
            return false;

        astronaut.Ribbons.Add(new AstronautRibbon(id, title, badgeCode, colorHex, bodyId, ut));
        // Auto-promote experience level every 2 ribbons (up to Level 5)
        astronaut.ExperienceLevel = System.Math.Clamp(1 + astronaut.Ribbons.Count / 2, astronaut.ExperienceLevel, 5);
        return true;
    }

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

        AwardRibbon(astronaut, $"flag_{bodyId}", $"{bodyName} Flag Planter", "FLG", "#52E588", bodyId, ut);
        return flag;
    }

    public HashSet<string> GetBodiesWithFlags() =>
        new(PlantedFlags.Select(f => f.BodyId), StringComparer.OrdinalIgnoreCase);
}
