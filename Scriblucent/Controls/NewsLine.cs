using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Controls;

/// <summary>Something found in the note, to be taken into the set or left.</summary>
internal sealed class ReviewItem(StudyFinding finding, Func<ReviewItem, Action> take) : INotifyPropertyChanged
{
    private Action? _undo;

    public StudyFinding Finding => finding;
    /// <summary>Taken, left, or null while it waits.</summary>
    public bool? IsTaken { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Decide(bool? taken)
    {
        if (IsTaken == taken) return;
        _undo?.Invoke();
        _undo = taken == true ? take(this) : null;
        IsTaken = taken;
        PropertyChanged?.Invoke(this, new(nameof(IsTaken)));
    }
}

/// <summary>All that was found, until everything is taken or left.</summary>
internal sealed class Review(IReadOnlyList<ReviewItem> items)
{
    public IReadOnlyList<ReviewItem> Items { get; } = items;
    public int Left => Items.Count(item => item.IsTaken is null);
}

/// <summary>The line above a set whose note was written on since: that it changed, and only when asked, what
/// AI finds new there. It promises nothing AI has not read yet.</summary>
internal sealed class NewsLine : SetLine
{
    private enum Stage { Changed, Reading, Review, Nothing, Failed }

    private readonly DocumentBar _bar;
    private readonly Button _stop, _look, _all, _later, _done, _close;
    private readonly IconLabel _lookLabel = new() { Kind = AppIconKind.AiGenerated, KeepsWord = true };
    private Stage _stage;
    private StudyRun? _run;
    private Review? _review;
    /// <summary>What to remember once all of it is decided, and what is remembered until then.</summary>
    private NoteSeen? _next, _before;
    private int _checking;

    /// <summary>What the set remembers of its note changed: it is kept at once.</summary>
    internal event Action<NoteSeen?>? Kept;

    internal NewsLine(DocumentBar bar)
    {
        _bar = bar;
        _stop = Word(() => _run?.Stop());
        _look = Word(Look, _lookLabel);
        ToolTipService.SetShowOnDisabled(_look, true);
        _all = Word(TakeAll);
        _later = Word(Later);
        _done = Word(() => Close(remember: false));
        _close = Cross(() => Close(remember: true));
        bar.Relinked += Check;
    }

    internal NoteSeen? Seen { get; private set; }

    /// <summary>What the set remembered when it was opened.</summary>
    internal void Begin(NoteSeen? seen) => Seen = seen;

    internal void Keep(NoteSeen? seen)
    {
        if (Seen == seen) return;
        Seen = seen;
        Kept?.Invoke(seen);
    }

    /// <summary>A run filled the set: from here on the note is compared with what it read.</summary>
    internal async void Remember(StudyRun run)
    {
        if (run.Note is not { } note) return;
        _checking++;
        Keep(await RecordAsync(note, run.Markdown));
    }

    /// <summary>The time is not known, so the texts are compared once more; <see cref="CheckAsync"/> puts it in.</summary>
    private static Task<NoteSeen> RecordAsync(Guid note, string markdown) => Task.Run(() => new NoteSeen(note, default, NoteRecord.Take(markdown)));

    private bool IsBusy => _stage == Stage.Reading && IsOpen || _review is { Left: > 0 } && _stage == Stage.Review && IsOpen;

    /// <summary>Compares the note with what the set remembers of it, once nothing more urgent is to be done.</summary>
    internal void Check() => Dispatcher.BeginInvoke(async () => await CheckAsync(), DispatcherPriority.Background);

    internal async Task CheckAsync()
    {
        if (Editor is not { } editor || IsBusy || editor.Line.IsRunning) return;
        var checking = ++_checking;
        try
        {
            if (!AiFeatureGate.IsEnabled || _bar.NoteFor(null) is not { } note || _bar.Notes?.Stand(note) is not { } now) { Hide(); return; }
            if (Seen is { } same && same.Note == note && now.At != default && now.At == same.At) { Hide(); return; }
            if (await now.Text() is not { } text || checking != _checking) return;
            // Linked just now, also while there is nothing in it yet, or made before sets remembered: from here on.
            if (Seen is not { } seen || seen.Note != note)
            {
                var first = await RecordAsync(note, text) with { At = now.At };
                if (checking == _checking) { Hide(); Keep(first); }
                return;
            }
            if (editor.IsEmpty) { Hide(); return; }
            var changed = await Task.Run(() => NoteRecord.Changed(seen.Text, StudyNote.Read(text)).Count > 0);
            if (checking != _checking || IsBusy) return;
            if (!changed)
            {
                // Saved with the set's next change; by itself it is not worth writing the library for.
                Seen = seen with { At = now.At };
                Hide();
            }
            else if (!IsOpen)
            {
                _stage = Stage.Changed;
                Show(true, animate: IsLoaded && !editor.Line.IsOpen);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException) { CrashLog.Append("NewsLine", error); }
    }

    private void Hide()
    {
        if (IsOpen && _stage is Stage.Changed or Stage.Failed) End();
    }

    /// <summary>The set is put away for a new one: what was found was about the old.</summary>
    internal void Forget()
    {
        _checking++;
        if (IsOpen) End();
    }

    private void End()
    {
        (_run, _review, _next) = (null, null, null);
        Editor?.ShowReview(null);
        Show(false, animate: Editor?.Line.IsOpen != true);
    }

    protected override void Opened(bool open) => _bar.ShowLines();

    private async void Look()
    {
        if (Editor is not { } editor || StudyRun.Current is not null || Seen is not { } seen || _bar.Notes?.Stand(seen.Note) is not { } now) return;
        string? text;
        try { text = await now.Text(); }
        catch (Exception error) when (error is IOException or InvalidDataException) { CrashLog.Append("NewsLine", error); return; }
        if (text is null || StudyRun.Current is not null) return;
        // Put off, and the note is as it was: what was found is still true.
        if (_review is { Left: > 0 } && _run is { State: StudyState.Done } last && last.Markdown == text) { Go(Stage.Review); return; }
        if (Views.AiModelDialog.Choose(Window.GetWindow(this)) is not { } model) return;
        (_review, _next, _checking) = (null, null, _checking + 1);
        editor.ShowReview(null);
        var run = _run = new StudyRun(editor.Makes, model, seen.Note, Set, text) { Against = new(seen.Text, editor.Pieces, editor.Mains) };
        run.Changed += OnRunChanged;
        Go(Stage.Reading);
        await run.RunAsync(StudyRun.NextSeed());
    }

    private void Go(Stage stage)
    {
        _stage = stage;
        if (stage == Stage.Review) Editor?.ShowReview(_review);
        Tell();
    }

    private async void OnRunChanged()
    {
        if (_run is not { IsRunning: false } run) { Tell(); return; }
        run.Changed -= OnRunChanged;
        run.See();
        if (Editor is not { } editor) return;
        var whole = run.State is StudyState.Done or StudyState.Nothing;
        // Left early, not everything was read: the note is told of again.
        var next = whole ? await RecordAsync(run.Note!.Value, run.Markdown) : null;
        if (_run != run || Editor is null) return;
        (_before, _next) = (Seen, next);
        if (run.Found.Count > 0)
        {
            _review = new([.. run.Found.Select(finding => new ReviewItem(finding, editor.Take))]);
            foreach (var item in _review.Items) item.PropertyChanged += (_, _) => OnDecided();
            Go(Stage.Review);
        }
        else if (run.State == StudyState.Nothing) { Keep(next); Go(Stage.Nothing); }
        else Go(run.State == StudyState.Failed ? Stage.Failed : Stage.Changed);
    }

    private void OnDecided()
    {
        if (_next is not null) Keep(_review is { Left: 0 } ? _next : _before);
        Tell();
    }

    private void TakeAll()
    {
        foreach (var item in _review!.Items.Where(item => item.IsTaken is null).ToList()) item.Decide(true);
    }

    private void Later()
    {
        Editor?.ShowReview(null);
        Go(Stage.Changed);
    }

    /// <param name="remember">Not now: the note is taken as it is, and told of when it changes again.</param>
    private async void Close(bool remember)
    {
        var stand = remember && _stage is Stage.Changed or Stage.Failed && Seen is { } seen ? _bar.Notes?.Stand(seen.Note) : null;
        End();
        // What was written, or not read, meanwhile.
        if (!remember) Check();
        if (stand is not { } now || Seen is not { } old) return;
        var checking = ++_checking;
        try
        {
            if (await now.Text() is { } text && await RecordAsync(old.Note, text) is var record && checking == _checking) Keep(record with { At = now.At });
        }
        catch (Exception error) when (error is IOException or InvalidDataException) { CrashLog.Append("NewsLine", error); }
    }

    protected override (AppIconKind Icon, string What, string More, bool Works) Say()
    {
        var left = _review?.Left ?? 0;
        var over = _stage == Stage.Review && left == 0;
        _stop.Visibility = Shown(_stage == Stage.Reading);
        _look.Visibility = Shown(_stage is Stage.Changed or Stage.Failed);
        _all.Visibility = Shown(_stage == Stage.Review && left > 1);
        _later.Visibility = Shown(_stage == Stage.Review && left > 0);
        _done.Visibility = Shown(over);
        _close.Visibility = Shown(_stage is Stage.Changed or Stage.Failed or Stage.Nothing);
        _stop.Content = Text("AiStop");
        _lookLabel.Text = Text(_stage == Stage.Failed ? "TryAgain" : "NewsLook");
        _look.IsEnabled = StudyRun.Current is null;
        _look.ToolTip = _look.IsEnabled ? null : Text("AiBusy");
        _all.Content = Text("NewsTakeAll");
        _later.Content = Text("NewsLater");
        _done.Content = Text("NewsDone");
        Hint(_close, Text(_stage == Stage.Nothing ? "Close" : "NewsNotNow"));
        return _stage switch
        {
            Stage.Reading => (AppIconKind.AiGenerated, Before(_run!) ?? Text("NewsReading"), Beside(_run!), true),
            Stage.Review when over => (AppIconKind.Checkmark, Text("NewsAllDone"), Text(_next is null ? "NewsStopped" : "NewsAllDoneNote"), false),
            Stage.Review => (AppIconKind.AiGenerated, LocalizationService.Count("NewsLeftFormat", left), Text("NewsCheck"), false),
            Stage.Nothing => (AppIconKind.Checkmark, Text("NewsNothing"), "", false),
            Stage.Failed => (AppIconKind.Refresh, _run!.Problem, "", false),
            _ => (AppIconKind.Refresh, Text("NewsChanged"), Text(Editor!.Makes switch { StudyKind.Cards => "NewsSinceCards", StudyKind.Quiz => "NewsSinceQuiz", _ => "NewsSinceMap" }), false)
        };
    }

    /// <summary>The set is closed.</summary>
    internal void Leave()
    {
        _checking++;
        _bar.Relinked -= Check;
        if (_run is { } run) { run.Changed -= OnRunChanged; run.Stop(); }
        Editor = null;
    }
}
