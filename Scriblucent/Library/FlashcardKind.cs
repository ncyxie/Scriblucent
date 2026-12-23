using System.IO;
using System.Text.Json;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>Flashcard sets: counted by their cards, some of which are due for review.</summary>
internal sealed class FlashcardKind : LibraryKind<FlashcardSetDocument, FlashcardSetViewModel>
{
    internal override EditorDocumentKind Document => EditorDocumentKind.Flashcards;
    internal override DashboardMotionScope Scope => DashboardMotionScope.Flashcards;
    internal override string FileName => "flashcard-sets.json";

    internal override string UntitledKey => "FlashcardSetUntitled";
    internal override string CountFormatKey => "FlashcardSetCountFormat";
    internal override string DeleteKey => "DeleteFlashcardSet";
    internal override string EmptyPromptKey => "FlashcardsEmptyDashboardPrompt";
    internal override (string Key, string Name) MostFirst => ("flashcard-cards-desc", "SortByFlashcardCardsDesc");
    internal override (string Key, string Name) FewestFirst => ("flashcard-cards-asc", "SortByFlashcardCardsAsc");

    internal override bool CountsDue => true;
    internal override int DueIn(FlashcardSetDocument document)
    {
        var now = DateTime.Now;
        var due = 0;
        foreach (var card in document.Cards ?? []) if (FlashcardReviewScheduler.IsDue(card.DueDate, now)) due++;
        return due;
    }

    internal override LibrarySections ReadSections(AppSettings settings) => new()
    {
        Visible = settings.IsFlashcardGroupsSectionVisible, Expanded = settings.IsFlashcardGroupsSectionExpanded,
        GroupsVisible = settings.IsFlashcardDashboardGroupsSectionVisible, GroupsExpanded = settings.IsFlashcardDashboardGroupsSectionExpanded,
        UngroupedVisible = settings.IsFlashcardDashboardUngroupedSectionVisible, UngroupedExpanded = settings.IsFlashcardDashboardUngroupedSectionExpanded,
        GroupsFirst = settings.IsFlashcardDashboardGroupsFirst, Sort = settings.FlashcardSortOptionKey
    };

    internal override void WriteSections(AppSettings settings, in LibrarySections sections)
    {
        settings.IsFlashcardGroupsSectionVisible = sections.Visible; settings.IsFlashcardGroupsSectionExpanded = sections.Expanded;
        settings.IsFlashcardDashboardGroupsSectionVisible = sections.GroupsVisible; settings.IsFlashcardDashboardGroupsSectionExpanded = sections.GroupsExpanded;
        settings.IsFlashcardDashboardUngroupedSectionVisible = sections.UngroupedVisible; settings.IsFlashcardDashboardUngroupedSectionExpanded = sections.UngroupedExpanded;
        settings.IsFlashcardDashboardGroupsFirst = sections.GroupsFirst; settings.FlashcardSortOptionKey = sections.Sort;
    }

    internal override LibraryFile<FlashcardSetDocument>? ReadStore(Stream stream)
        => JsonSerializer.Deserialize<FlashcardSetStoreData>(stream) is { Sets: not null } store
            ? new(store.Sets, store.TrashedFlashcardSets ?? [], store.Groups ?? [], store.ManualOrder) : null;

    internal override object MakeStore(LibraryFile<FlashcardSetDocument> file)
        => new FlashcardSetStoreData { ManualOrder = file.Order!, Sets = file.Items, TrashedFlashcardSets = file.Trash, Groups = file.Groups! };

    /// <summary>The first versions kept loose cards in a file of their own: they become one set.</summary>
    internal override LibraryFile<FlashcardSetDocument>? ReadOlderFile(string folder)
    {
        var path = Path.Combine(folder, "flashcards.json");
        using var stream = LibraryFiles.Open(path);
        if (stream is null) return null;
        List<FlashcardItem> cards;
        try { cards = JsonSerializer.Deserialize<List<FlashcardItem>>(stream) ?? throw new JsonException("flashcards.json contains null."); }
        catch (JsonException)
        {
            LibraryFiles.KeepAside(path);
            throw;
        }
        return cards.Count == 0 ? null
            : new([new() { Title = LocalizationService.GetString("FlashcardsPreviewTitle"), Cards = cards }], [], null, null) { Migrated = true };
    }

    internal override IReadOnlyList<string> FilesNamedBy(IEnumerable<FlashcardSetDocument> documents) => documents
        .SelectMany(set => set.Cards ?? [])
        .SelectMany(card => new[] { card.QuestionImageFileName, card.QuestionAudioFileName, card.AnswerImageFileName, card.AnswerAudioFileName })
        .Where(fileName => !string.IsNullOrWhiteSpace(fileName)).Select(fileName => fileName!)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal override void SweepFiles(IReadOnlyList<string> named) => Task.Run(() => FlashcardMediaStorageService.DeleteOrphanedFiles(named));

    protected override void ClearView(FlashcardSetDocument copy) => copy.StudySession = new();

    private static readonly FlashcardItem Unlearnt = new();
    protected override void ClearLearning(FlashcardSetDocument copy) => copy.Cards = copy.Cards.ConvertAll(card => Learnt(card, Unlearnt));

    protected override void KeepLearning(FlashcardSetDocument document, FlashcardSetDocument now)
    {
        var known = now.Cards.DistinctBy(card => card.Id).ToDictionary(card => card.Id);
        document.Cards = document.Cards.ConvertAll(card => known.TryGetValue(card.Id, out var learnt) ? Learnt(card, learnt) : card);
        document.StudySession = now.StudySession;
    }

    /// <summary>The card, learnt as well as <paramref name="as"/> is.</summary>
    private static FlashcardItem Learnt(FlashcardItem card, FlashcardItem @as)
    {
        var copy = EditorHosting.Copy(card);
        (copy.IsKnown, copy.IsUnknown, copy.EaseFactor, copy.IntervalDays, copy.Repetitions, copy.DueDate, copy.LastReviewedAt, copy.Stability, copy.Difficulty)
            = (@as.IsKnown, @as.IsUnknown, @as.EaseFactor, @as.IntervalDays, @as.Repetitions, @as.DueDate, @as.LastReviewedAt, @as.Stability, @as.Difficulty);
        return copy;
    }

    internal override IEnumerable<Guid> Parts(FlashcardSetDocument document) => document.Cards.Select(card => card.Id);
    internal override string Describe(FlashcardSetDocument document) => Line(CreateItem(document).CardCountText, document.Cards.Select(card => card.Question));

    internal override FlashcardSetDocument New() => NewDocumentDefaults.Flashcards();
    internal override FlashcardSetViewModel CreateItem(FlashcardSetDocument document) => new(document);

    internal override bool ContainsText(FlashcardSetDocument document, string query)
        => document.Cards.Any(card => Holds(card.Question, query) || Holds(card.Answer, query) || Holds(card.Category, query));

    // Its reminders and how its cards are learnt are not copied.
    internal override FlashcardSetDocument Copy(FlashcardSetDocument source) => AsCopy(new()
    {
        SetNames = source.SetNames.ToDictionary(pair => pair.Key, pair => pair.Value),
        Cards = source.Cards.Select(card => new FlashcardItem
        {
            Id = Guid.NewGuid(),
            Question = card.Question,
            Answer = card.Answer,
            Category = card.Category,
            Hint = card.Hint,
            SetIndex = card.SetIndex,
            IsKnown = card.IsKnown,
            IsUnknown = card.IsUnknown,
            IsStarred = card.IsStarred,
            QuestionImageFileName = card.QuestionImageFileName,
            QuestionAudioFileName = card.QuestionAudioFileName,
            AnswerImageFileName = card.AnswerImageFileName,
            AnswerAudioFileName = card.AnswerAudioFileName
        }).ToList(),
        FlipDelayMilliseconds = source.FlipDelayMilliseconds,
        StudyDueCardsOnly = source.StudyDueCardsOnly
    }, source);

    protected override void PutContent(FlashcardSetDocument target, FlashcardSetDocument source)
    {
        target.SetNames = source.SetNames;
        target.Cards = source.Cards;
        target.StudySession = source.StudySession;
        target.FlipDelayMilliseconds = source.FlipDelayMilliseconds;
        target.StudyDueCardsOnly = source.StudyDueCardsOnly;
    }

    protected override void TidyContent(FlashcardSetDocument document)
    {
        document.SetNames = document.SetNames?
            .Where(pair => pair.Key >= 1 && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value.Trim()) ?? new Dictionary<int, string>();
        if (!document.SourceNoteId.HasValue || document.SourceNoteId == Guid.Empty)
        {
            var migratedLinkedNoteId = document.Cards?
                .Where(card => card != null)
                .Select(card => card.LinkedNoteId)
                .FirstOrDefault(id => id.HasValue && id != Guid.Empty);
            document.SourceNoteId = migratedLinkedNoteId;
        }
        document.Cards = document.Cards?
            .Where(card => card != null)
            .Select(card => WithReviewState(new FlashcardItem
            {
                Id = card.Id == Guid.Empty ? Guid.NewGuid() : card.Id,
                LinkedNoteId = card.LinkedNoteId,
                Question = card.Question?.Trim() ?? string.Empty,
                Answer = card.Answer?.Trim() ?? string.Empty,
                Category = card.Category?.Trim() ?? string.Empty,
                Hint = card.Hint?.Trim() ?? string.Empty,
                SetIndex = Math.Max(1, card.SetIndex),
                IsKnown = card.IsKnown && !card.IsUnknown,
                IsUnknown = card.IsUnknown && !card.IsKnown,
                IsStarred = card.IsStarred,
                EaseFactor = card.EaseFactor,
                IntervalDays = card.IntervalDays,
                Repetitions = card.Repetitions,
                DueDate = card.DueDate,
                LastReviewedAt = card.LastReviewedAt,
                Stability = card.Stability,
                Difficulty = card.Difficulty,
                QuestionImageFileName = card.QuestionImageFileName,
                QuestionAudioFileName = card.QuestionAudioFileName,
                AnswerImageFileName = card.AnswerImageFileName,
                AnswerAudioFileName = card.AnswerAudioFileName
            }))
            .ToList() ?? new List<FlashcardItem>();
        document.StudySession ??= new FlashcardStudySession();

        var cardIds = document.Cards.Select(card => card.Id).ToHashSet();
        document.StudySession.CurrentSetIndex = Math.Max(1, document.StudySession.CurrentSetIndex);
        if (document.StudySession.CurrentCardId.HasValue && !cardIds.Contains(document.StudySession.CurrentCardId.Value))
            document.StudySession.CurrentCardId = null;
        document.StudySession.History = document.StudySession.History
            .Where(id => cardIds.Contains(id))
            .ToList();
        if (document.StudySession.HistoryPosition >= document.StudySession.History.Count)
            document.StudySession.HistoryPosition = document.StudySession.History.Count - 1;
        if (document.StudySession.HistoryPosition < -1)
            document.StudySession.HistoryPosition = -1;

        if (document.FlipDelayMilliseconds > 0)
            document.FlipDelayMilliseconds = AppSettings.NormalizeFlashcardFlipDelayMilliseconds(document.FlipDelayMilliseconds);
    }

    /// <summary>
    /// Backfills SM-2 scheduling state for cards saved before spaced repetition existed -
    /// detected by never having been touched by the scheduler (no repetitions, no due date).
    /// Previously-known cards are seeded as if graded Good once so existing progress doesn't
    /// suddenly show as "all due right now"; previously-unknown cards are due immediately,
    /// matching what an Again grade would produce. Never-studied cards are left at field
    /// defaults, which FlashcardReviewScheduler.IsDue already treats as due/new. Idempotent -
    /// once a card has real SM-2 data, Repetitions is no longer 0 and this is a no-op.
    /// </summary>
    private static FlashcardItem WithReviewState(FlashcardItem card)
    {
        if (card.Repetitions != 0 || card.DueDate.HasValue)
            return card;

        if (card.IsKnown)
        {
            card.Repetitions = 1;
            card.IntervalDays = 6;
            card.DueDate = DateTime.Now.Date.AddDays(6);
        }
        else if (card.IsUnknown)
        {
            card.DueDate = DateTime.Now.Date;
        }

        return card;
    }
}
