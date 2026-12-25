using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>Reminders as they are kept: in order of time, their notes trimmed.</summary>
internal static class ScheduleEntries
{
    internal static List<NoteScheduleEntry> Normalize(IEnumerable<NoteScheduleEntry>? schedules)
    {
        if (schedules is null)
            return new List<NoteScheduleEntry>();

        return schedules
            .Where(entry => entry != null)
            .Select(entry =>
            {
                var kept = entry.Copy();
                kept.Note = (entry.Note ?? string.Empty).Trim();
                return kept;
            })
            .OrderBy(entry => entry.ScheduledAt)
            .ThenBy(entry => entry.Note, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal static bool Same(IReadOnlyList<NoteScheduleEntry> left, IReadOnlyList<NoteScheduleEntry> right)
    {
        if (left.Count != right.Count)
            return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].ScheduledAt != right[i].ScheduledAt || left[i].Urgency != right[i].Urgency)
                return false;

            if (!string.Equals(left[i].Note ?? string.Empty, right[i].Note ?? string.Empty, StringComparison.Ordinal))
                return false;
        }

        return true;
    }
}
