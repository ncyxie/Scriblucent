using System.IO;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>Which parts of a dashboard are shown and open, and its order, as the settings keep them.</summary>
internal struct LibrarySections
{
    internal bool Visible, Expanded, GroupsVisible, GroupsExpanded, UngroupedVisible, UngroupedExpanded, GroupsFirst;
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
/// What sets flashcards, quizzes and mind maps apart from each other, and the only place that does:
/// their file, what they count, which of their text is searched, how they are tidied and copied, and
/// their words. Everything else is <see cref="DocumentLibrary{TDocument,TItem}"/>'s.
/// </summary>
internal abstract class LibraryKind<TDocument, TItem> where TDocument : class, ILibraryDocument where TItem : LibraryItemViewModel<TDocument>
{
    internal abstract EditorDocumentKind Document { get; }
    internal abstract DashboardMotionScope Scope { get; }
    internal abstract string FileName { get; }

    // ---- Words ------------------------------------------------------------------------------------

    internal abstract string UntitledKey { get; }
    /// <summary>"12 quizzes".</summary>
    internal abstract string CountFormatKey { get; }
    /// <summary>The title of the question before deleting one; its text is the same with "ConfirmationFormat".</summary>
    internal abstract string DeleteKey { get; }
    internal abstract string EmptyPromptKey { get; }
    /// <summary>The same where AI is turned off and cannot be suggested.</summary>
    internal virtual string EmptyPromptWithoutAiKey => EmptyPromptKey;

    /// <summary>Whether some of its documents wait to be reviewed, and how much of one does now.</summary>
    internal virtual bool CountsDue => false;
    internal virtual int DueIn(TDocument document) => 0;

    /// <summary>The orders by what is counted, most first and fewest first.</summary>
    internal abstract (string Key, string Name) MostFirst { get; }
    internal abstract (string Key, string Name) FewestFirst { get; }
    internal IReadOnlyList<(string Key, string Name)> Sorts => field ??= [.. All, MostFirst, FewestFirst];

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
    /// <summary>The files of their own that documents keep (pictures, sound), by name; null when the
    /// kind has none.</summary>
    internal virtual IReadOnlyList<string>? FilesNamedBy(IEnumerable<TDocument> documents) => null;
    /// <summary>Clears every such file but these.</summary>
    internal virtual void SweepFiles(IReadOnlyList<string> named) { }

    // ---- Documents --------------------------------------------------------------------------------

    /// <summary>A new, empty one.</summary>
    internal abstract TDocument New();
    internal abstract TItem CreateItem(TDocument document);
    internal abstract bool ContainsText(TDocument document, string query);
    /// <summary>A new document with the same content, under a new title and id.</summary>
    internal abstract TDocument Copy(TDocument source);
    /// <summary>The content of <paramref name="source"/> into the one the library holds.</summary>
    protected abstract void PutContent(TDocument target, TDocument source);
    protected abstract void TidyContent(TDocument document);

    internal void Tidy(TDocument document)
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
        target.GroupId = source.GroupId;
        target.Schedules = source.Schedules;
        target.IsPinned = source.IsPinned;
        PutContent(target, source);
    }

    /// <summary>What every copy takes from its original, into a document made by <see cref="Copy"/>.</summary>
    protected static TDocument AsCopy(TDocument copy, TDocument source)
    {
        copy.Id = Guid.NewGuid();
        copy.Title = $"{source.Title} (Copy)";
        copy.Tags = source.Tags.ToList();
        copy.CreatedAt = DateTime.UtcNow;
        copy.LastModified = DateTime.Now;
        copy.AiModelDisplayName = source.AiModelDisplayName;
        copy.SourceNoteId = source.SourceNoteId;
        copy.GroupId = source.GroupId;
        copy.IsPinned = source.IsPinned;
        return copy;
    }

    protected static bool Holds(string? text, string query) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}
