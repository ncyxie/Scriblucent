namespace Scriblucent.Models;

/// <summary>What the bell remembers of the reminders whose time has come. What each says and whose it is
/// stays in the calendar: one removed or moved there leaves the bell too.</summary>
public sealed class BellState
{
    /// <summary>Reminders up to here have come; null before the bell first looked.</summary>
    public DateTime? CheckedUntil { get; set; }
    public bool DoNotDisturb { get; set; }
    public List<ArrivedReminder> Arrived { get; set; } = [];
}

public sealed class ArrivedReminder
{
    public Guid Owner { get; set; }
    public DateTime At { get; set; }
    /// <summary>It came while the app was closed.</summary>
    public bool Missed { get; set; }
    public bool Seen { get; set; }
    /// <summary>An important one's card was answered.</summary>
    public bool Answered { get; set; }
    /// <summary>Put off: its card comes back then.</summary>
    public DateTime? LaterAt { get; set; }
}
