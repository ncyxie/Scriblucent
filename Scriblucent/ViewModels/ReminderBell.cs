using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent.ViewModels;

/// <summary>A reminder in the bell's list, and on the card of an important one.</summary>
public sealed record BellRow(ArrivedReminder Arrived, CalendarScheduledItemViewModel Item, bool IsNew)
{
    private static string L(string key) => LocalizationService.GetString(key);
    public bool IsImportant => Item.Urgency == ReminderUrgency.Important;
    /// <summary>What to do; one without words is about its document.</summary>
    public string Words => Item.HasDescription ? Item.ScheduleNote : Item.Title;
    private string Owner => Item.HasDescription ? Item.Title : Item.TypeText;
    public string Under => string.Join(" \u00b7 ", new[] { Owner, IsImportant ? L("ReminderImportant") : "", Arrived.Missed ? L("BellMissed") : "" }.Where(part => part.Length > 0));
    public string UnderOnCard => Owner + " \u00b7 " + (Arrived.At.Date == DateTime.Today ? Item.TimeText : LocalizationService.When(Arrived.At));
    public string When => ReminderBell.WhenShort(Arrived.At);
    public string Details => string.Join(Environment.NewLine, new[] { Words, Under, LocalizationService.When(Arrived.At) });
}

/// <summary>
/// The reminders whose time has come. Each is told by its urgency: a silent one never gets here, a normal
/// one is a row and a number, an important one also asks (<see cref="Asking"/>) until it is answered.
/// While people do not want to be disturbed everything still comes, and nothing shows.
/// </summary>
public sealed class ReminderBell : INotifyPropertyChanged
{
    internal static readonly TimeSpan PutOff = TimeSpan.FromMinutes(10);
    /// <summary>One that comes later than this was missed: the app was closed or the computer slept.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    /// <summary>The clock may be set or the computer sleep: it is looked at this often while something is ahead.</summary>
    private static readonly TimeSpan Glance = TimeSpan.FromMinutes(1);

    private readonly Func<BellState> _state;
    private readonly Action _save;
    private readonly Func<DateTime> _now;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly HashSet<ArrivedReminder> _fresh = [];
    private Dictionary<(Guid Owner, DateTime At), CalendarScheduledItemViewModel> _reminders = [];
    private (int Count, bool DoNotDisturb, BellRow? Asking) _shown;
    private bool _complete, _isLooking;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>A reminder was chosen: its document is to be opened.</summary>
    internal event Action<CalendarScheduledItemViewModel>? Opening;

    internal ReminderBell(Func<BellState> state, Action save, Func<DateTime>? now = null)
    {
        (_state, _save, _now) = (state, save, now ?? (() => DateTime.Now));
        _timer.Tick += (_, _) => Check();
    }

    public IReadOnlyList<BellRow> New { get; private set; } = [];
    public IReadOnlyList<BellRow> Earlier { get; private set; } = [];
    public bool HasNew => New.Count > 0;
    public bool HasEarlier => Earlier.Count > 0;
    public bool HasRows => HasNew || HasEarlier;
    /// <summary>How many came since the list was last looked at.</summary>
    public int Count { get; private set; }
    public bool ShowsCount => Count > 0 && !DoNotDisturb;
    /// <summary>The important one that waits for an answer, the oldest first.</summary>
    public BellRow? Asking { get; private set; }

    public bool DoNotDisturb
    {
        get => _state().DoNotDisturb;
        set
        {
            if (DoNotDisturb == value) return;
            _state().DoNotDisturb = value;
            _save();
            Show();
        }
    }

    /// <summary>The list is open: what is new there has been seen, and stays under "New" until it closes.</summary>
    internal bool IsLooking
    {
        get => _isLooking;
        set
        {
            if (_isLooking == value) return;
            _isLooking = value;
            _fresh.Clear();
            Show(again: true);
        }
    }

    /// <summary>Takes the calendar's reminders as they now are.</summary>
    /// <param name="complete">Every library has been read: before that nothing can be said to have come.</param>
    internal void Follow(IReadOnlyList<CalendarScheduledItemViewModel> reminders, bool complete)
    {
        // What came until now came by the reminders as they were: one written for a time already past does not ring.
        if (_complete) Arrive();
        var before = _reminders;
        _reminders = [];
        foreach (var item in reminders)
            if (item.Urgency != ReminderUrgency.Silent
                && (!_reminders.TryGetValue((item.OwnerId, item.ScheduledAt), out var same) || same.Urgency != ReminderUrgency.Important))
                _reminders[(item.OwnerId, item.ScheduledAt)] = item;
        var minute = _now().AddSeconds(-60);
        if (complete && !_complete) Arrive();
        // One written for this very minute is meant to.
        else if (complete) Arrive(_reminders.Keys.Where(key => key.At > minute && !before.ContainsKey(key)));
        _complete = complete;
        Show();
    }

    private void Check()
    {
        if (_complete) Arrive();
        Show();
    }

    private void Arrive()
    {
        var state = _state();
        var since = state.CheckedUntil ?? _now();
        state.CheckedUntil = _now();
        Arrive(_reminders.Keys.Where(key => key.At > since));
    }

    private void Arrive(IEnumerable<(Guid Owner, DateTime At)> reminders)
    {
        var (state, now) = (_state(), _now());
        var come = reminders.Where(key => key.At <= now && !state.Arrived.Exists(known => known.Owner == key.Owner && known.At == key.At)).ToArray();
        if (come.Length == 0) return;
        state.Arrived.RemoveAll(old => old.At < now - Kept);
        state.Arrived.AddRange(come.Select(key => new ArrivedReminder { Owner = key.Owner, At = key.At, Missed = now - key.At > Late }));
        _save();
    }

    /// <param name="again">Also when it is what is shown already: the day or the language may be another.</param>
    private void Show(bool again = false)
    {
        var (state, now) = (_state(), _now());
        var came = state.Arrived.Where(arrived => _reminders.ContainsKey((arrived.Owner, arrived.At))).OrderByDescending(arrived => arrived.At).ToArray();
        if (_isLooking && came.Where(arrived => !arrived.Seen).ToArray() is { Length: > 0 } unseen)
        {
            foreach (var arrived in unseen) { arrived.Seen = true; _fresh.Add(arrived); }
            _save();
        }
        bool IsNew(ArrivedReminder arrived) => !arrived.Seen || _fresh.Contains(arrived);
        var rows = came.Select(arrived => new BellRow(arrived, _reminders[(arrived.Owner, arrived.At)], IsNew(arrived))).ToArray();
        var waiting = rows.Where(row => row.IsImportant && !row.Arrived.Answered).ToArray();
        var asking = DoNotDisturb ? null : waiting.LastOrDefault(row => row.Arrived.LaterAt is not { } later || later <= now);
        var count = came.Count(arrived => !arrived.Seen);
        var shown = (count, DoNotDisturb, asking);
        if (again || shown != _shown || !rows.SequenceEqual(New.Concat(Earlier)))
        {
            _shown = shown;
            New = [.. rows.Where(row => row.IsNew)];
            Earlier = [.. rows.Where(row => !row.IsNew)];
            (Count, Asking) = (count, asking);
            foreach (var name in new[] { nameof(New), nameof(Earlier), nameof(HasNew), nameof(HasEarlier), nameof(HasRows), nameof(Count), nameof(ShowsCount), nameof(Asking), nameof(DoNotDisturb) })
                PropertyChanged?.Invoke(this, new(name));
        }

        // Nothing ahead, nothing to wake up for.
        var next = _reminders.Keys.Select(key => key.At).Concat(waiting.Select(row => row.Arrived.LaterAt ?? now)).Where(at => at > now).DefaultIfEmpty().Min();
        _timer.Stop();
        if (next == default || !_complete) return;
        var wait = next - now;
        _timer.Interval = wait < Glance ? wait + TimeSpan.FromMilliseconds(20) : Glance;
        _timer.Start();
    }

    internal void RefreshLanguage() => Show(again: true);

    internal void Open(BellRow row)
    {
        Answer(row);
        Opening?.Invoke(row.Item);
    }

    internal void Answer(BellRow row)
    {
        row.Arrived.Answered = row.Arrived.Seen = true;
        _save();
        Show();
    }

    internal void Later(BellRow row)
    {
        row.Arrived.LaterAt = _now() + PutOff;
        row.Arrived.Seen = true;
        _save();
        Show();
    }

    /// <summary>Empties the list, and with it the cards that wait.</summary>
    internal void Clear()
    {
        _state().Arrived.Clear();
        _fresh.Clear();
        _save();
        Show();
    }

    /// <summary>The app is closing: what comes from now on is missed.</summary>
    internal void Leave()
    {
        _timer.Stop();
        if (!_complete) return;
        Arrive();
        _save();
    }

    /// <summary>When something came, as short as it can be told: today's by the hour, the others by the day.</summary>
    internal static string WhenShort(DateTime at) => (DateTime.Today - at.Date).Days switch
    {
        0 => at.ToString("HH:mm", CultureInfo.CurrentCulture),
        1 => LocalizationService.GetString("BellYesterday"),
        _ => at.ToString(at.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture)
    };
}
