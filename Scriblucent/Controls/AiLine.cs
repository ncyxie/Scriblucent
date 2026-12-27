using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Controls;

/// <summary>The editor of a set that AI fills. What it is given is finished: nothing is corrected later.</summary>
internal interface IStudySetEditor
{
    StudyKind Makes { get; }
    /// <summary>What it is made with is kept in the set.</summary>
    void MadeWith(AiModel model);
    /// <summary>"16 cards".</summary>
    string CountText { get; }
    bool IsEmpty { get; }
    void AddMade(IReadOnlyList<StudyItem> items);
    void AddMade(MapBranch branch);
    /// <summary>Takes everything out of the set. What it returns brings it back, in place of what came since.</summary>
    Action PutAway();
    /// <summary>More is coming: where the next one goes is shown.</summary>
    void ShowComing(bool coming);
    /// <summary>The answers are open while the set is being checked.</summary>
    void ShowAnswers(bool shown);
    UndoNotice Undone { get; }
    AiLine Line { get; }
    NewsLine News { get; }
    void Fill(StudyRun run) => Line.Fill(run);

    /// <summary>What it is made of, to be compared with its note.</summary>
    IReadOnlyList<SetPiece> Pieces { get; }
    /// <summary>The main branches of a map.</summary>
    IReadOnlyList<string>? Mains => null;
    /// <summary>Puts something found in the note into the set. What it returns takes it out again.</summary>
    Action Take(ReviewItem item);
    /// <summary>What was found stands where it is looked through; null when that is over.</summary>
    void ShowReview(Review? review);
}

/// <summary>The line above a set that AI makes: how far it is, with Stop; then to check it, with Make again.
/// It stays until it is closed.</summary>
internal sealed class AiLine : SetLine
{
    private readonly Button _stop, _use, _again, _close;
    private readonly IconLabel _againLabel = new() { Kind = AppIconKind.Refresh, KeepsWord = true };
    private StudyRun? _run;
    private Action? _bringBack;
    private bool _tip;

    private readonly Func<Guid?> _note;
    private readonly Func<Guid, string?> _noteText;

    /// <summary>The person closed it.</summary>
    internal event Action? Dismissed;

    /// <param name="note">The note the set is linked to; null when there is none.</param>
    internal AiLine(Func<Guid?> note, Func<Guid, string?> noteText)
    {
        (_note, _noteText) = (note, noteText);
        _stop = Word(() => _run?.Stop());
        _use = Word(UseBest);
        _again = Word(MakeAgain, _againLabel);
        ToolTipService.SetShowOnDisabled(_again, true);
        _close = Cross(Close);
    }

    /// <summary>It fills the set now.</summary>
    internal bool IsRunning => _run is { IsRunning: true };

    protected override void Opened(bool open) => Editor?.ShowAnswers(open);

    /// <summary>Fills the set with what the run makes.</summary>
    internal async void Fill(StudyRun run, Action? bringBack = null)
    {
        (_run, _bringBack, _tip) = (run, bringBack, false);
        run.Changed += OnRunChanged;
        // Kept in the set only once there is something in it: a set nothing came for is not saved.
        var named = false;
        void Came(Action<IStudySetEditor> add)
        {
            if (Editor is not { } editor) return;
            add(editor);
            if (!named)
            {
                editor.MadeWith(run.Model);
                editor.News.Remember(run);
            }
            named = true;
            Tell();
        }
        run.ItemsCame += items => Came(editor => editor.AddMade(items));
        run.BranchCame += branch => Came(editor => editor.AddMade(branch));
        Editor?.ShowComing(true);
        Show(true, animate: IsLoaded);
        Tell();
        await run.RunAsync(StudyRun.NextSeed());
    }

    private void OnRunChanged()
    {
        if (_run is { IsRunning: false } run)
        {
            run.Changed -= OnRunChanged;
            Editor?.ShowComing(false);
            // Nothing new came: what was there before is worth more than an empty set.
            if (_bringBack is { } back)
            {
                if (Editor?.IsEmpty == true) { Editor.Undone.Hide(); back(); }
                else Editor?.Undone.LeaveSoon();
                _bringBack = null;
            }
            var settings = AppSettingsService.Load();
            if (run.State == StudyState.Done && run.Model == AiModel.Faster && run.Language is not (null or "English") && !settings.AiModelTipShown && AiModel.Best.RunsWell(AiComputer.Here))
            {
                _tip = settings.AiModelTipShown = true;
                AppSettingsService.Save(settings);
            }
        }
        Tell();
    }

    protected override (AppIconKind Icon, string What, string More, bool Works) Say()
    {
        var editor = Editor!;
        var count = editor.CountText;
        var state = _run?.State ?? StudyState.Done;
        var running = IsRunning;
        var what = state switch
        {
            StudyState.Preparing or StudyState.Downloading => Before(_run!)!,
            StudyState.Reading => Text(_run!.Kind == StudyKind.Quiz ? "AiReadingQuiz" : "AiReading"),
            StudyState.Writing => string.Format(Text("AiSoFarFormat"), count),
            StudyState.Stopped => editor.IsEmpty ? Text("AiStopped") : string.Format(Text("AiStoppedFormat"), count),
            StudyState.Nothing => Text("AiNothing"),
            StudyState.Failed => _run!.Problem,
            _ => count
        };
        var more = running ? Beside(_run!)
            : state == StudyState.Nothing ? Text("AiNothingNote")
            : editor.IsEmpty ? ""
            : state == StudyState.Failed ? string.Format(Text("AiKeptFormat"), count)
            : Text(_tip ? "AiModelTip" : "AiCheck");
        _stop.Content = Text("AiStop");
        _use.Content = Text("AiModelTipUse");
        _againLabel.Text = Text(state == StudyState.Failed ? "TryAgain" : "AiMakeAgain");
        Hint(_close, Text(editor.Makes == StudyKind.Map ? "Close" : "AiCloseLine"));
        _stop.Visibility = Shown(running);
        _use.Visibility = Shown(!running && _tip);
        _again.Visibility = Shown(!running && AiFeatureGate.IsEnabled && _note() is not null);
        _again.IsEnabled = StudyRun.Current is null;
        _again.ToolTip = Text(_again.IsEnabled ? "AiMakeAgainNote" : "AiBusy");
        _close.Visibility = Shown(!running);
        if (IsLoaded && _run is { IsRunning: false }) _run.See();
        return (AppIconKind.AiGenerated, what, more, running);
    }

    private void UseBest()
    {
        var settings = AppSettingsService.Load();
        settings.AiModelKey = AiModel.Best.Key;
        AppSettingsService.Save(settings);
        _tip = false;
        Tell();
    }

    private void MakeAgain()
    {
        if (Editor is not { } editor || StudyRun.Current is not null || _note() is not { } note) return;
        if (_noteText(note) is not { } text || !StudyRun.HasEnough(text)) { ModernDialog.ShowInfo(Window.GetWindow(this), Text("AiTooLittleTitle"), Text("AiTooLittle")); return; }
        if (Views.AiModelDialog.Choose(Window.GetWindow(this)) is not { } model) { Tell(); return; }
        Action? back = null;
        if (!editor.IsEmpty)
        {
            editor.News.Forget();
            var (put, seen) = (editor.PutAway(), editor.News.Seen);
            back = () => { put(); editor.News.Keep(seen); editor.News.Check(); };
            editor.Undone.Show(Text("AiOldPutAway"), "", () => { _bringBack = null; _run?.Stop(); back(); Tell(); }, Text("AiBringBack"), stays: true);
        }
        Fill(new StudyRun(editor.Makes, model, note, Set, text), back);
    }

    private void Close()
    {
        Show(false, animate: true);
        Dismissed?.Invoke();
    }

    /// <summary>The set is closed: what came stays, nothing more comes.</summary>
    internal void Leave()
    {
        if (_run is { } run) { run.Changed -= OnRunChanged; run.Stop(); }
        Editor = null;
    }
}
