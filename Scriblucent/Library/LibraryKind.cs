using System.IO;
using System.Text.Json;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>Which parts of a dashboard are shown and open, and its order, as the settings keep them.</summary>
internal struct LibrarySections
{
    internal bool GroupsVisible, UngroupedVisible, UngroupedExpanded, GroupsFirst;
    internal string Sort;
}

/// <summary>What a library's file holds. Its groups are null in the oldest files, which were a bare
/// list of documents.</summary>
internal sealed record LibraryFile<TDocument>(List<TDocument> Items, List<TDocument> Trash, List<LibraryGroupData>? Groups, List<Guid>? Order)
{
    /// <summary>Read from an older file: to be saved in today's.</summary>
    internal bool Migrated { get; init; }
}

/// <summary>
/// What sets notes, flashcards, quizzes and mind maps apart from each other:
/// their file, what they count, which of their text is searched, how they are tidied and copied, and
/// their words. Everything else is <see cref="DocumentLibrary{TDocument,TItem}"/>'s.
/// </summary>
internal abstract class LibraryKind<TDocument, TItem> where TDocument : class, ILibraryDocument where TItem : LibraryItemViewModel<TDocument>
{
    internal abstract EditorDocumentKind Document { get; }
    internal abstract DashboardMotionScope Scope { get; }
    internal abstract string FileName { get; }
    /// <summary>The file and the folder its documents' earlier versions are in; null when each document keeps its own.</summary>
    internal virtual string? HistoryName => Path.GetFileNameWithoutExtension(FileName) + "-history";

    // ---- Words ------------------------------------------------------------------------------------

    internal abstract string UntitledKey { get; }
    /// <summary>"12 quizzes".</summary>
    internal abstract string CountFormatKey { get; }
    internal abstract string EmptyPromptKey { get; }
    /// <summary>The same where AI is turned off and cannot be suggested.</summary>
    internal virtual string EmptyPromptWithoutAiKey => EmptyPromptKey;

    /// <summary>Whether some of its documents wait to be reviewed, and how much of one does now.</summary>
    internal virtual bool CountsDue => false;
    internal virtual int DueIn(TDocument document) => 0;

    /// <summary>The orders by what is counted, most first and then fewest first; none when nothing is.</summary>
    internal virtual (string Key, string Name)[] ByCount => [];
    internal IReadOnlyList<(string Key, string Name)> Sorts => field ??= [.. All, .. ByCount];

    internal abstract LibrarySections ReadSections(AppSettings settings);
    internal abstract void WriteSections(AppSettings settings, in LibrarySections sections);

    // ---- The file ---------------------------------------------------------------------------------

    /// <summary>The file's content, or null when it is not in today's format.</summary>
    internal abstract LibraryFile<TDocument>? ReadStore(Stream stream);
    /// <summary>Brings a document as it was read up to date, before anything else looks at it.</summary>
    internal virtual void Migrate(TDocument document) { }
    internal abstract object MakeStore(LibraryFile<TDocument> file);
    /// <summary>A file from before this one, looked for where this one is missing.</summary>
    internal virtual LibraryFile<TDocument>? ReadOlderFile(string folder) => null;
    /// <summary>The first document of a library that has no file yet.</summary>
    internal virtual TDocument? Starter() => null;
    /// <summary>Mends how documents stand to each other, trashed ones too. True when that is to be saved.</summary>
    internal virtual bool Mend(IReadOnlyCollection<TDocument> documents) => false;
    /// <summary>The files of their own that documents keep (pictures, sound), by name; null when the
    /// kind has none.</summary>
    internal virtual IReadOnlyList<string>? FilesNamedBy(IEnumerable<TDocument> documents) => null;
    /// <summary>Clears every such file but these.</summary>
    internal virtual void SweepFiles(IReadOnlyList<string> named) { }

    // ---- What an editor makes, and its History ------------------------------------------------------

    /// <summary>All an editor makes of a document, as text: two that read the same leave nothing to
    /// save. Where it stands and how it is looked at are left out, everything else is in, so that a
    /// new field cannot be forgotten.</summary>
    internal string State(TDocument document) => JsonSerializer.Serialize(WithoutPlace(document));

    /// <summary>What a version in the History keeps: all of that but the log of its studying, which grows and is never gone back to.</summary>
    internal string Version(TDocument document)
    {
        var copy = WithoutPlace(document);
        ClearLog(copy);
        return JsonSerializer.Serialize(copy);
    }

    protected virtual void ClearLog(TDocument copy) { }

    /// <summary>The same without what studying adds to it.</summary>
    internal string Authored(TDocument document)
    {
        var copy = WithoutPlace(document);
        ClearLearning(copy);
        return JsonSerializer.Serialize(copy);
    }

    private TDocument WithoutPlace(TDocument document)
    {
        var copy = EditorHosting.Copy(document);
        copy.Id = Guid.Empty;
        copy.CreatedAt = copy.LastModified = default;
        copy.GroupId = null;
        copy.IsPinned = copy.IsDeleted = copy.AiReviewNoticeDismissed = false;
        copy.DeletedAt = null;
        copy.IsEditorTagsPanelOpen = null;
        copy.NoteSeen = null;
        copy.Schedules = [];
        ClearView(copy);
        return copy;
    }

    /// <summary>What only tells how it is looked at, cleared in a copy that shares the document's lists.</summary>
    protected virtual void ClearView(TDocument copy) { }
    /// <summary>What studying adds, cleared likewise.</summary>
    protected virtual void ClearLearning(TDocument copy) { }
    /// <summary>What studying added to <paramref name="now"/>, into a document whose content was brought back.</summary>
    protected virtual void KeepLearning(TDocument document, TDocument now) { }
    /// <summary>The cards, questions or nodes it is made of.</summary>
    internal virtual IEnumerable<Guid> Parts(TDocument document) => [];
    /// <summary>What is in it, in a line: how many, and the first few.</summary>
    internal virtual string? Describe(TDocument document) => null;

    /// <summary>The content of an earlier version into a document of its own.</summary>
    internal void BringBack(TDocument document, TDocument version)
    {
        var now = EditorHosting.Copy(document);
        document.Title = version.Title;
        document.Tags = version.Tags;
        document.SourceNoteId = version.SourceNoteId;
        document.AiModelDisplayName = version.AiModelDisplayName;
        PutContent(document, version);
        KeepLearning(document, now);
    }

    protected static string Line(string count, IEnumerable<string?> texts)
        => string.Join(" · ", texts.Where(text => !string.IsNullOrWhiteSpace(text)).Take(6).Prepend(count));

    // ---- Documents --------------------------------------------------------------------------------

    /// <summary>A new, empty one.</summary>
    internal abstract TDocument New();
    internal abstract TItem CreateItem(TDocument document);
    internal abstract bool ContainsText(TDocument document, string query);
    /// <summary>A new document with the same content, under a new title and id.</summary>
    internal abstract TDocument Copy(TDocument source);
    /// <summary>The content of <paramref name="source"/> into the one the library holds.</summary>
    protected abstract void PutContent(TDocument target, TDocument source);
    protected virtual void TidyContent(TDocument document) { }

    internal virtual void Tidy(TDocument document)
    {
        document.Id = document.Id == Guid.Empty ? Guid.NewGuid() : document.Id;
        document.Title = string.IsNullOrWhiteSpace(document.Title) ? LocalizationService.GetString(UntitledKey) : document.Title.Trim();
        document.Tags = document.Tags?
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
        document.CreatedAt = document.CreatedAt == default ? DateTime.UtcNow : document.CreatedAt;
        document.LastModified = document.LastModified == default ? DateTime.Now : document.LastModified;
        document.AiModelDisplayName = document.AiModelDisplayName?.Trim() ?? string.Empty;
        TidyContent(document);
    }

    internal void Put(TDocument target, TDocument source)
    {
        target.Title = source.Title;
        target.Tags = source.Tags;
        target.CreatedAt = source.CreatedAt;
        target.LastModified = source.LastModified;
        target.AiModelDisplayName = source.AiModelDisplayName;
        target.AiReviewNoticeDismissed = source.AiReviewNoticeDismissed || target.AiReviewNoticeDismissed;
        target.SourceNoteId = source.SourceNoteId;
        target.NoteSeen = source.NoteSeen;
        target.GroupId = source.GroupId;
        target.Schedules = source.Schedules;
        target.IsPinned = source.IsPinned;
        target.IsEditorTagsPanelOpen = source.IsEditorTagsPanelOpen;
        PutContent(target, source);
    }

    /// <summary>What every copy takes from its original, into a document made by <see cref="Copy"/>.</summary>
    protected static TDocument AsCopy(TDocument copy, TDocument source)
    {
        copy.Id = Guid.NewGuid();
        copy.Title = source.Title + LocalizationService.GetString("PageCopySuffix");
        copy.Tags = source.Tags.ToList();
        copy.CreatedAt = DateTime.UtcNow;
        copy.LastModified = DateTime.Now;
        copy.AiModelDisplayName = source.AiModelDisplayName;
        copy.SourceNoteId = source.SourceNoteId;
        copy.NoteSeen = source.NoteSeen;
        copy.GroupId = source.GroupId;
        copy.IsPinned = source.IsPinned;
        return copy;
    }

    protected static bool Holds(string? text, string query) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}
