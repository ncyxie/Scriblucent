using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>What a library asks of the app around it, and what it tells it: everything the notes
/// share with the libraries is here, and nothing of any one library.</summary>
internal interface ILibraryHost
{
    IDashboardMotionHost? MotionHost { get; }
    /// <summary>Asks about open documents with changes before they go. False: not now.</summary>
    Func<IReadOnlyList<EditorDocumentKey>, bool>? EditorRemovalGuard { get; }
    AppSettings Settings { get; }
    int RecentItemsLimit { get; }
    /// <summary>Where the libraries are kept, and whether that is the person's own place (not a test's).</summary>
    string LibraryFolder { get; }
    bool IsOwnFolder { get; }
    /// <summary>Whether this library's dashboard is in front.</summary>
    bool Shows(EditorDocumentKind kind);
    GroupDisclosureState GetGroupDisclosure(DashboardMotionScope scope, Guid groupId);

    // ---- Motion the notes' cards make too ------------------------------------------------------------

    /// <summary>Lets leaving groups fade before they are taken out. False: take them out now.</summary>
    bool TryAnimateGroupRemovals(DashboardMotionScope scope, IReadOnlyList<Guid> leaving, Action rebuild);
    void CommitDashboardPinToggle(DashboardMotionScope scope, object item, bool pinning, Action notify, Action sort, Action save);
    void CommitDashboardScheduleToggle(DashboardMotionScope scope, object item, bool scheduled, Action notify, Action update, Action save);
    void QueueSearchFilterApply(Action apply, bool deleting);

    // ---- What is told -----------------------------------------------------------------------------------

    void SaveAppSettings();
    /// <summary>The cards on a dashboard, or their order, changed: what is chosen among them follows.</summary>
    void DashboardItemsChanged();
    /// <summary>Documents came or went: what is chosen is checked against them.</summary>
    void EnsureMassSelectionConsistency();
    void NotifyTrashChanged();
    /// <summary>Documents went to the trash by a step that can be undone.</summary>
    void MovedToTrash(TrashedStep step);
    void RefreshCalendarScheduledNotes();
    void RefreshActivityStats();
    void LibraryReady(EditorDocumentKind kind);
    void LibraryLoadFailed(EditorDocumentKind kind, Exception error);
    /// <summary>Saved, loaded or changed, and with it perhaps what is due.</summary>
    void LibraryChanged(EditorDocumentKind kind);
    /// <summary>A change could not be saved, and was put back.</summary>
    void SaveFailed();
    /// <summary>Titles changed elsewhere than in their own tabs.</summary>
    void TitlesChanged(EditorDocumentKind kind, IReadOnlyList<RenameChange> titles);
}
