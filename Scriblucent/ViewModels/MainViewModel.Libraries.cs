using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>
/// Flashcards, quizzes and mind maps, each a library of its own, and what they ask of the app
/// around them. Whatever can be done to their documents is the library's; what is here is only what
/// needs them and the notes side by side.
/// </summary>
public partial class MainViewModel : ILibraryHost
{
    public DocumentLibrary<FlashcardSetDocument, FlashcardSetViewModel> FlashcardSets { get; }
    public DocumentLibrary<MindMapDocument, MindMapViewModel> MindMaps { get; }
    public DocumentLibrary<QuizDocument, QuizViewModel> Quizzes { get; }

    /// <summary>In the order the app lists them.</summary>
    internal IReadOnlyList<IDocumentLibrary> Libraries { get; }

    /// <summary>The library of a kind; null for notes, which are not in one.</summary>
    internal IDocumentLibrary? LibraryOf(EditorDocumentKind kind) => Libraries.FirstOrDefault(library => library.Kind == kind);

    private EditorDocumentKind _activeKind;
    /// <summary>The kind the dashboard in front shows.</summary>
    internal EditorDocumentKind ActiveKind => _activeKind;
    /// <summary>The library in front; null while that is the notes.</summary>
    internal IDocumentLibrary? ActiveLibrary => LibraryOf(_activeKind);

    /// <summary>Which of the two card sections the dashboard in front shows; each kind keeps its own choice.</summary>
    public bool ShowsGroupsHere
    {
        get => ActiveLibrary?.IsGroupsVisible ?? IsGroupsSectionVisible;
        set { if (ActiveLibrary is { } library) library.IsGroupsVisible = value; else IsGroupsSectionVisible = value; }
    }
    public bool ShowsUngroupedHere
    {
        get => ActiveLibrary?.IsUngroupedVisible ?? IsUngroupedSectionVisible;
        set { if (ActiveLibrary is { } library) library.IsUngroupedVisible = value; else IsUngroupedSectionVisible = value; }
    }

    /// <summary>The toolbar over the dashboards shows the one in front.</summary>
    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (!ReferenceEquals(sender, ActiveLibrary)) return;
        switch (change.PropertyName)
        {
            case nameof(IDocumentLibrary.IsGroupsVisible): OnPropertyChanged(nameof(ShowsGroupsHere)); break;
            case nameof(IDocumentLibrary.IsUngroupedVisible): OnPropertyChanged(nameof(ShowsUngroupedHere)); break;
            case nameof(IDocumentLibrary.SearchQuery): OnPropertyChanged(nameof(ActiveSearchQuery)); break;
            case nameof(IDocumentLibrary.SortKey): OnPropertyChanged(nameof(ActiveSortButtonText)); break;
            case nameof(IDocumentLibrary.HasTagFilters): OnPropertyChanged(nameof(ActiveHasTagFilters)); break;
            case nameof(IDocumentLibrary.HasActiveTagFilters):
                OnPropertyChanged(nameof(ActiveHasActiveTagFilters));
                OnPropertyChanged(nameof(ActiveTagFilterButtonText));
                break;
        }
    }

    // ---- What a library asks ------------------------------------------------------------------------

    AppSettings ILibraryHost.Settings => _settings;
    int ILibraryHost.RecentItemsLimit => _recentItemsLimit;
    string ILibraryHost.LibraryFolder => LibraryFolder;
    private string LibraryFolder => PersistenceDirectoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent");
    bool ILibraryHost.IsOwnFolder => PersistenceDirectoryOverride is null;
    bool ILibraryHost.Shows(EditorDocumentKind kind) => _activeKind == kind;
    GroupDisclosureState ILibraryHost.GetGroupDisclosure(DashboardMotionScope scope, Guid groupId) => GetGroupDisclosure(scope, groupId);

    bool ILibraryHost.TryAnimateGroupRemovals(DashboardMotionScope scope, IReadOnlyList<Guid> leaving, Action rebuild) => TryAnimateGroupRemovals(scope, leaving, rebuild);
    void ILibraryHost.CommitDashboardPinToggle(DashboardMotionScope scope, object item, bool pinning, Action notify, Action sort, Action save)
        => CommitDashboardPinToggle(scope, item, pinning, notify, sort, save);
    void ILibraryHost.CommitDashboardScheduleToggle(DashboardMotionScope scope, object item, bool scheduled, Action notify, Action update, Action save)
        => CommitDashboardScheduleToggle(scope, item, scheduled, notify, update, save);
    void ILibraryHost.QueueSearchFilterApply(Action apply, bool deleting) => QueueSearchFilterApply(apply, deleting);

    // ---- What a library tells -------------------------------------------------------------------------

    void ILibraryHost.SaveAppSettings() => SaveAppSettings();
    void ILibraryHost.DashboardItemsChanged() => _dashboardSelectionScope?.RefreshItems();
    void ILibraryHost.EnsureMassSelectionConsistency() => EnsureMassSelectionConsistency();
    void ILibraryHost.NotifyTrashChanged() => NotifyTrashChanged();
    void ILibraryHost.RefreshCalendarScheduledNotes() => RefreshCalendarScheduledNotes();
    void ILibraryHost.RefreshActivityStats() => RefreshActivityStats();

    void ILibraryHost.LibraryReady(EditorDocumentKind kind)
    {
        OnPropertyChanged(nameof(IsActiveDashboardReady));
        OnPropertyChanged(nameof(CanCreateDashboardItem));
        CommandManager.InvalidateRequerySuggested();
        LibraryOf(kind)!.NotifyPresentationChanged();
        EnableDashboardRevealMotionIfActive(kind);
    }

    void ILibraryHost.LibraryLoadFailed(EditorDocumentKind kind, Exception error) => NotifyLoadFailed(kind, error);

    void ILibraryHost.LibraryChanged(EditorDocumentKind kind)
    {
        if (LibraryOf(kind)!.CountsDue) FlashcardsDueChanged?.Invoke(this, EventArgs.Empty);
    }

    void ILibraryHost.SaveFailed() => TellSaveFailed("LibrarySaveFailed");

    void ILibraryHost.TitlesChanged(EditorDocumentKind kind, IReadOnlyList<RenameChange> titles)
    {
        if (Application.Current?.MainWindow is MainWindow host) host.EditorWorkspace.ApplyRenamedTitles(kind, titles);
    }

    // ---- The side panel ----------------------------------------------------------------------------------

    /// <summary>What the side panel lists for a kind: the pages themselves, or a library.</summary>
    internal ITreeSource TreeSource(EditorDocumentKind kind) => LibraryOf(kind) ?? (ITreeSource)this;

    /// <summary>The flashcards changed, and with them perhaps how many are due.</summary>
    internal event EventHandler? FlashcardsDueChanged;

    /// <summary>A day may have passed, and cards come due with it: the panel catches up.</summary>
    internal void CheckFlashcardsDue()
    {
        FlashcardSets.Check();
        FlashcardsDueChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every card to review now, trash left out (none while the library is not loaded).</summary>
    internal int FlashcardsDue() => FlashcardSets.Items.Sum(set => ((ITreeSource)FlashcardSets).DueOf(set.Document));

    /// <summary>The kind the side panel shows, remembered.</summary>
    internal EditorDocumentKind PagesPanelKind
    {
        get => Enum.TryParse<EditorDocumentKind>(_settings.PagesPanelKind, out var kind) && Enum.IsDefined(kind) ? kind : EditorDocumentKind.Note;
        set
        {
            if (PagesPanelKind == value) return;
            _settings.PagesPanelKind = value.ToString();
            var settings = AppSettingsService.Load();
            settings.PagesPanelKind = _settings.PagesPanelKind;
            AppSettingsService.Save(settings);
        }
    }

    /// <summary>Asks before one document goes to the trash, as its dashboard does; several, as the
    /// dashboard's selection does.</summary>
    internal static bool ConfirmTrash(Window? owner, IDocumentLibrary library, IReadOnlyCollection<Guid> ids)
    {
        if (owner is null) return true;
        string title, question;
        if (ids.Count > 1) (title, question) = ("MassSelectDeleteSelected", string.Format(LocalizationService.GetString("DeleteSelectedNotesConfirmation"), ids.Count));
        else if (ids.Count == 1 && library.Find(ids.First()) is { } item)
            (title, question) = (library.DeleteKey, string.Format(LocalizationService.GetString(library.DeleteKey + "ConfirmationFormat"), item.Document.Title));
        else return false;
        return ModernDialog.ConfirmDanger(owner, LocalizationService.GetString(title), question, LocalizationService.GetString("Confirm"));
    }

    // ---- Undo and groups: the notes' or a library's ---------------------------------------------------------

    internal bool UndoStep(EditorDocumentKind kind) => LibraryOf(kind)?.Undo() ?? PageHistory.Undo();
    internal bool RedoStep(EditorDocumentKind kind) => LibraryOf(kind)?.Redo() ?? PageHistory.Redo();

    /// <summary>A group as its menu acts on it, also when its dashboard's search or filters hide it.</summary>
    internal object? GroupOf(EditorDocumentKind kind, Guid id) => LibraryOf(kind) is { } library ? library.GroupOf(id) : PageGroup(id);

    internal string NameOfGroup(EditorDocumentKind kind, Guid id) => LibraryOf(kind)?.NameOfGroup(id) ?? EnsureGroupMetadata(id).Name;

    internal static string GroupName(object group) => group switch { NoteGroupViewModel notes => notes.Name, LibraryGroupViewModel items => items.Name, _ => "" };

    internal void ColorGroup(object group, string color)
    {
        if (group is LibraryGroupViewModel items) LibraryOf(items.Kind)!.ColorGroup(items, color);
        else if (group is NoteGroupViewModel notes) SetGroupBackgroundColor(notes, color);
    }

    internal void NameGroup(object group, string name)
    {
        if (group is LibraryGroupViewModel items) LibraryOf(items.Kind)!.RenameGroup(items, name);
        else if (group is NoteGroupViewModel notes) RenameGroup(notes, name);
    }

    /// <summary>The group gone: its documents to the trash, or left ungrouped.</summary>
    internal void DisbandAnyGroup(object group, bool deleteItems)
    {
        if (group is LibraryGroupViewModel items) LibraryOf(items.Kind)!.DisbandGroup(items, deleteItems);
        else if (group is NoteGroupViewModel notes) DisbandGroup(notes, deleteItems);
    }
}
