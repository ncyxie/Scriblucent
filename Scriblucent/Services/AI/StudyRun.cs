using System.IO;
using System.Net.Http;

namespace Scriblucent.Services.AI;

internal enum StudyState { Preparing, Downloading, Reading, Writing, Done, Nothing, Stopped, Failed }

/// <summary>One making of a set from a note, from the click to the last card. One runs at a time in the whole
/// app; everything here happens on the window's thread, the work itself does not.</summary>
internal sealed class StudyRun
{
    private static readonly StudyWorker Worker = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _branches = [];

    /// <summary>The one at work, or null.</summary>
    public static StudyRun? Current { get; private set; }

    /// <summary>A run began, ended, or came further.</summary>
    public static event Action? CurrentChanged;

    public StudyRun(StudyKind kind, AiModel model, Guid? note, Guid set, string markdown)
        => (Kind, Model, Note, Set, Markdown) = (kind, model, note, set, markdown);

    /// <summary>The set there is already: only what the note says beyond it is made.</summary>
    public StudySet? Against { get; init; }
    /// <summary>What it found against that set, in the order it was found.</summary>
    public List<StudyFinding> Found { get; } = [];
    /// <summary>The note as it is read.</summary>
    public string Markdown { get; }

    public StudyKind Kind { get; }
    public AiModel Model { get; }
    public Guid? Note { get; }

    /// <summary>The set it fills.</summary>
    public Guid Set { get; }
    public StudyState State { get; private set; }

    /// <summary>Cards, questions or main branches so far.</summary>
    public int Count { get; private set; }

    /// <summary>Of the download; null when there is none to tell.</summary>
    public int? Percent { get; private set; }

    /// <summary>The graphics card failed, so the processor went on.</summary>
    public bool IsSlower { get; private set; }

    /// <summary>The graphics card it should run on, and the one it does run on, when the first was not found.</summary>
    public (string Wanted, string Found)? OtherCard { get; private set; }

    /// <summary>What a person needs to know about a failure.</summary>
    public string Problem { get; private set; } = "";

    /// <summary>In English; null when Windows cannot tell.</summary>
    public string? Language { get; private set; }

    public bool IsRunning => State < StudyState.Done;

    /// <summary>The person had what came of it before them.</summary>
    public bool IsSeen { get; private set; }

    public void See()
    {
        if (IsSeen) return;
        IsSeen = true;
        CurrentChanged?.Invoke();
    }

    /// <summary>Another one each time; tests and probes ask for one they know.</summary>
    internal static Func<uint> NextSeed { get; set; } = () => (uint)Random.Shared.Next();

    public event Action? Changed;
    public event Action<IReadOnlyList<StudyItem>>? ItemsCame;
    public event Action<MapBranch>? BranchCame;

    /// <summary>Whether a note says enough to make anything of it.</summary>
    public static bool HasEnough(string markdown) => StudyNote.Clean(markdown) is { Length: > 0 } clean && StudyNote.Read(clean).Sections.Sum(s => s.Size) >= 5;

    /// <summary>What came is kept.</summary>
    public void Stop() => Finish(StudyState.Stopped);

    /// <param name="seed">Another seed, another choice of words; the same one makes the same set again.</param>
    public async Task RunAsync(uint seed)
    {
        if (Current is not null) throw new InvalidOperationException("Another set is being made.");
        Current = this;
        var here = SynchronizationContext.Current ?? new SynchronizationContext();
        // What is still on its way when it ends is not shown any more.
        void Show(Action change) => here.Post(_ => { if (IsRunning) { change(); Tell(); } }, null);
        void Slower() => Show(() => IsSlower = true);
        var choice = AppSettingsService.Load().AiRunsOn;
        var card = AiComputer.CardFor(choice)?.Name;
        var wanted = choice == "" ? card : choice;
        void RunsOn(string found) { if (found != "" && wanted is not null && found != wanted) Show(() => OtherCard = (wanted, found)); }
        var begun = false;
        using var trace = StudyTrace.Begin(Kind, Model, seed, Markdown);
        Worker.Slower += Slower;
        Worker.RunsOn += RunsOn;
        Tell();
        try
        {
            await AiModelFiles.EnsureAsync(Model, new Progress<AiDownload>(x =>
            {
                if (!IsRunning) return;
                (State, Percent) = x.Percent is null ? (StudyState.Preparing, null) : (StudyState.Downloading, x.Percent);
                Tell();
            }), _stop.Token);
            (State, Percent) = (StudyState.Reading, null);
            Tell();
            var note = await ReadNoteAsync();
            await Worker.BeginAsync(Model, card, _stop.Token);
            begun = true;
            var model = trace?.Around(Worker) ?? Worker;
            void Log(string line) => trace?.Write(line);
            await Task.Run(() => Against is { } set
                ? set.LookAsync(Kind, note, model, seed, found => Show(() => { StudyFinding.Join(Found, found); Count = Found.Count; }), Log, _stop.Token)
                : new StudyMaker(note, model, seed, _stop.Token)
                {
                    Items = items => Show(() => { State = StudyState.Writing; Count += items.Count; ItemsCame?.Invoke(items); }),
                    Branch = branch => Show(() => { State = StudyState.Writing; _branches.Add(branch.Name); Count = _branches.Count; BranchCame?.Invoke(branch); }),
                    Log = Log
                }.MakeAsync(Kind), _stop.Token);
            // After what the work has posted.
            here.Post(_ => Finish(Count > 0 ? StudyState.Done : StudyState.Nothing), null);
        }
        catch (OperationCanceledException) { Finish(StudyState.Stopped); }
        catch (Exception ex)
        {
            if (IsRunning) CrashLog.Append("StudyRun", ex);
            trace?.Write(ex.ToString());
            here.Post(_ => { Problem = Explain(ex); Finish(StudyState.Failed); }, null);
        }
        finally
        {
            Worker.Slower -= Slower;
            Worker.RunsOn -= RunsOn;
            if (begun) Worker.End();
        }
    }

    /// <summary>One short question beside whatever is being made.</summary>
    /// <param name="model">Answers it when none is at work.</param>
    internal static Task<StudyAnswer> AskAsync(StudyAsk ask, AiModel model, CancellationToken cancel)
        => Task.Run(() => Worker.AskAsideAsync(ask, model, AiComputer.CardFor(AppSettingsService.Load().AiRunsOn)?.Name, cancel), cancel);

    /// <summary>Has the model ready for a question that is about to come.</summary>
    internal static Task LoadAsync(AiModel model)
        => Task.Run(() => Worker.LoadAsideAsync(model, AiComputer.CardFor(AppSettingsService.Load().AiRunsOn)?.Name));

    private async Task<StudyNote> ReadNoteAsync()
    {
        var note = await Task.Run(() => StudyNote.Read(Markdown));
        var language = await Task.Run(() => TextLanguage.Of(note));
        Language = TextLanguage.EnglishName(language);
        if (!AppSettingsService.Load().RepairLettersForAi || LetterRepair.Dictionary(language) is not { } key || !LetterRepair.IsWorthTrying(note.Whole)) return note;
        try
        {
            if (!SpellCheckDictionaryService.IsDictionaryDownloaded(key))
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                patience.CancelAfter(TimeSpan.FromSeconds(30));
                await SpellCheckDictionaryService.DownloadDictionaryAsync(key, patience.Token);
            }
            if (await SpellCheckDictionaryService.GetOrLoadWordListAsync(key, _stop.Token) is not { } words) return note;
            return await Task.Run(() => StudyNote.Read(Markdown, new LetterRepair(words, _stop.Token)));
        }
        catch (Exception) when (!_stop.IsCancellationRequested) { return note; } // without its dictionary the note is read as typed
    }

    private void Finish(StudyState state)
    {
        if (!IsRunning) return;
        (State, Percent) = (state, null);
        _stop.Cancel();
        if (Current == this) Current = null;
        Tell();
    }

    private void Tell()
    {
        Changed?.Invoke();
        CurrentChanged?.Invoke();
    }

    internal static string Explain(Exception ex) => ex switch
    {
        AiNoSpaceException space => string.Format(Localization.LocalizationService.GetString("AiProblemSpaceFormat"), Math.Ceiling(space.Missing / (double)(1L << 30) * 10) / 10),
        HttpRequestException or InvalidDataException => Localization.LocalizationService.GetString("AiProblemDownload"),
        AiTooLongException => Localization.LocalizationService.GetString("AiProblemTooLong"),
        _ => Localization.LocalizationService.GetString("AiProblemWorker")
    };

    /// <summary>The app closes: the worker goes with it.</summary>
    public static void Shutdown()
    {
        Current?.Stop();
        Worker.Dispose();
    }
}
