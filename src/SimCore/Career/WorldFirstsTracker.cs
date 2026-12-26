namespace Apogee.SimCore.Career;

public enum MilestoneCategory
{
    Altitude,
    Speed,
    Distance,
    Orbital
}

public sealed record WorldFirstMilestone(
    string Id,
    string Title,
    MilestoneCategory Category,
    string BodyId,
    double ThresholdValue,
    double RewardFunds,
    double RewardScience,
    double RewardReputation);

/// <summary>
/// Aurelia World-Firsts Record-Keeping Society:
/// Automatically awards Funds, Science, and Reputation whenever the player breaks new
/// altitude (1 km -> 70 km), speed (150 m/s -> 2,500 m/s), distance, or planetary exploration records,
/// without consuming any Mission Control contract slots (authentic KSP progression pacing).
/// </summary>
public sealed class WorldFirstsTracker
{
    private readonly List<WorldFirstMilestone> _milestones;
    private readonly HashSet<string> _achievedIds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<WorldFirstMilestone> AllMilestones => _milestones;
    public IReadOnlyCollection<string> AchievedIds => _achievedIds;

    public WorldFirstsTracker()
    {
        _milestones =
        [
            // Altitude Records (Aurelia)
            new("alt_1km", "Altitude Record: 1,000 m", MilestoneCategory.Altitude, "aurelia", 1_000.0, 2_500.0, 1.5, 3.0),
            new("alt_3_5km", "Altitude Record: 3,500 m", MilestoneCategory.Altitude, "aurelia", 3_500.0, 4_000.0, 2.0, 4.0),
            new("alt_7_5km", "Altitude Record: 7,500 m", MilestoneCategory.Altitude, "aurelia", 7_500.0, 6_000.0, 3.0, 5.0),
            new("alt_15km", "Altitude Record: 15 km", MilestoneCategory.Altitude, "aurelia", 15_000.0, 9_000.0, 4.0, 6.0),
            new("alt_30km", "Altitude Record: 30 km (Upper Stratosphere)", MilestoneCategory.Altitude, "aurelia", 30_000.0, 12_000.0, 5.0, 8.0),
            new("alt_70km", "Spaceflight! Crossed Kármán Line (70 km)", MilestoneCategory.Altitude, "aurelia", 70_000.0, 20_000.0, 10.0, 15.0),

            // Speed Records (Aurelia)
            new("spd_150", "Speed Record: 150 m/s", MilestoneCategory.Speed, "aurelia", 150.0, 2_000.0, 1.0, 2.0),
            new("spd_340", "Supersonic! Speed Record: 340 m/s (Mach 1)", MilestoneCategory.Speed, "aurelia", 340.0, 4_500.0, 2.5, 5.0),
            new("spd_750", "Speed Record: 750 m/s", MilestoneCategory.Speed, "aurelia", 750.0, 7_500.0, 3.5, 7.0),
            new("spd_1500", "Hypersonic! Speed Record: 1,500 m/s", MilestoneCategory.Speed, "aurelia", 1_500.0, 12_000.0, 5.0, 10.0),
            new("spd_2200", "Orbital Velocity! Speed Record: 2,200 m/s", MilestoneCategory.Speed, "aurelia", 2_200.0, 18_000.0, 8.0, 14.0),

            // Distance from Launchpad Records
            new("dist_1km", "Distance Record: 1 km from Space Center", MilestoneCategory.Distance, "aurelia", 1_000.0, 2_000.0, 1.0, 2.0),
            new("dist_5km", "Distance Record: 5 km from Space Center", MilestoneCategory.Distance, "aurelia", 5_000.0, 4_500.0, 2.0, 4.0),
            new("dist_20km", "Distance Record: 20 km Downrange", MilestoneCategory.Distance, "aurelia", 20_000.0, 8_000.0, 3.0, 6.0),

            // Major Orbital & Planetary Firsts
            new("first_orbit", "World First: Stable Aurelia Orbit", MilestoneCategory.Orbital, "aurelia", 70_000.0, 35_000.0, 18.0, 25.0),
            new("first_selene_soi", "World First: Selene Lunar Encounter", MilestoneCategory.Orbital, "selene", 0.0, 45_000.0, 24.0, 30.0),
            new("first_mintaka_soi", "World First: Mintaka Encounter", MilestoneCategory.Orbital, "mintaka", 0.0, 55_000.0, 30.0, 35.0)
        ];
    }

    public void RestoreAchieved(IEnumerable<string> ids)
    {
        _achievedIds.Clear();
        foreach (string id in ids)
            _achievedIds.Add(id);
    }

    public List<WorldFirstMilestone> Evaluate(
        string bodyId,
        double altitudeAslMeters,
        double surfaceSpeedMs,
        double distanceFromPadMeters,
        bool isStableOrbit)
    {
        var newlyEarned = new List<WorldFirstMilestone>();

        foreach (var m in _milestones)
        {
            if (_achievedIds.Contains(m.Id))
                continue;
            if (!string.Equals(m.BodyId, bodyId, StringComparison.OrdinalIgnoreCase))
                continue;

            bool met = m.Category switch
            {
                MilestoneCategory.Altitude => altitudeAslMeters >= m.ThresholdValue,
                MilestoneCategory.Speed => surfaceSpeedMs >= m.ThresholdValue,
                MilestoneCategory.Distance => distanceFromPadMeters >= m.ThresholdValue,
                MilestoneCategory.Orbital when m.Id == "first_orbit" => isStableOrbit,
                MilestoneCategory.Orbital => true, // Entered target body SoI
                _ => false
            };

            if (met)
            {
                _achievedIds.Add(m.Id);
                newlyEarned.Add(m);
            }
        }

        return newlyEarned;
    }
}
