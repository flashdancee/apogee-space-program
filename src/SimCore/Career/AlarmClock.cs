namespace Apogee.SimCore.Career;

public enum AlarmType
{
    ManeuverNode,
    Apoapsis,
    Periapsis,
    TransferWindow,
    CustomTimer
}

public sealed record MissionAlarm(
    string Id,
    string Title,
    AlarmType Type,
    double TriggerUt,
    double LeadMarginSeconds = 30.0);

/// <summary>
/// Kerbal Alarm Clock equivalent: tracks upcoming mission alarms (Maneuver Nodes,
/// Transfer Windows, Ap/Pe) and automatically halts Time Warp before an event is missed.
/// </summary>
public sealed class AlarmClockManager
{
    private readonly List<MissionAlarm> _alarms = [];
    public IReadOnlyList<MissionAlarm> Alarms => _alarms;

    public MissionAlarm AddAlarm(string title, AlarmType type, double triggerUt, double leadMarginSeconds = 30.0)
    {
        var alarm = new MissionAlarm(
            Id: $"alm_{Guid.NewGuid().ToString("N")[..8]}",
            Title: title,
            Type: type,
            TriggerUt: triggerUt,
            LeadMarginSeconds: leadMarginSeconds);
        _alarms.Add(alarm);
        _alarms.Sort((a, b) => a.TriggerUt.CompareTo(b.TriggerUt));
        return alarm;
    }

    public bool RemoveAlarm(string id) =>
        _alarms.RemoveAll(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public void RestoreAlarms(IEnumerable<MissionAlarm> alarms)
    {
        _alarms.Clear();
        _alarms.AddRange(alarms.OrderBy(a => a.TriggerUt));
    }

    /// <summary>
    /// Checks if any alarm's (TriggerUt - LeadMarginSeconds) has been reached and returns triggered alarms.
    /// </summary>
    public List<MissionAlarm> PollTriggered(double currentUt)
    {
        var fired = new List<MissionAlarm>();
        for (int i = _alarms.Count - 1; i >= 0; i--)
        {
            var a = _alarms[i];
            if (currentUt >= a.TriggerUt - a.LeadMarginSeconds)
            {
                fired.Add(a);
                _alarms.RemoveAt(i);
            }
        }
        return fired;
    }
}
