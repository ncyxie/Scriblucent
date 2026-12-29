using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>What can be done to a document, from its card on a dashboard or its row in the side panel.</summary>
internal enum PageAction
{
    Open, OpenInNewTab, NewSubpage,
    Favorite, CopyLink, Icon, Rename, MoveTo, RemoveFromGroup, Duplicate,
    Export, Info, Schedule, ReplaceFromFile,
    Select,
    Delete,
}

/// <summary>What can be done to several chosen ones at once.</summary>
internal enum PageSelectionAction { MoveTo, AddToFavorites, RemoveFromFavorites, Rename, AddTags, Export }

/// <summary>
/// A document's menu, one list for all: a dashboard's card and the side panel's row offer the same
/// actions, named the same, in the same order, whichever kind it is. Pages add what only they have.
/// </summary>
internal static class PageActionCatalog
{
    private static readonly PageAction[][] All =
    [
        [PageAction.Open, PageAction.OpenInNewTab, PageAction.NewSubpage],
        [PageAction.Favorite, PageAction.CopyLink, PageAction.Icon, PageAction.Rename, PageAction.MoveTo, PageAction.RemoveFromGroup, PageAction.Duplicate],
        [PageAction.Export, PageAction.Info, PageAction.Schedule, PageAction.ReplaceFromFile],
        [PageAction.Select],
        [PageAction.Delete],
    ];

    /// <param name="grouped">It is in a group it can leave.</param>
    /// <param name="onDashboard">Replace from file is the dashboard's: the editor has its own.</param>
    internal static IReadOnlyList<IReadOnlyList<PageAction>> Menu(EditorDocumentKind kind, bool grouped, bool onDashboard)
    {
        return [.. All.Select(group => group.Where(Offered).ToArray())];
        bool Offered(PageAction action) => action switch
        {
            PageAction.NewSubpage or PageAction.CopyLink or PageAction.Icon or PageAction.Export => kind == EditorDocumentKind.Note,
            PageAction.ReplaceFromFile => kind == EditorDocumentKind.Note && onDashboard,
            PageAction.RemoveFromGroup => grouped,
            _ => true,
        };
    }

    /// <summary>The item's string key; Favorite reads as what it will do.</summary>
    internal static string HeaderKey(PageAction action, bool favorite) => action switch
    {
        PageAction.Open => "Open",
        PageAction.OpenInNewTab => "OpenInNewTab",
        PageAction.NewSubpage => "NewSubpage",
        PageAction.Favorite => favorite ? "RemoveFromFavorites" : "AddToFavorites",
        PageAction.CopyLink => "CopyLink",
        PageAction.Icon => "PageIconMenu",
        PageAction.Rename => "RenameApply",
        PageAction.MoveTo => "MoveTo",
        PageAction.RemoveFromGroup => "RemoveFromGroup",
        PageAction.Duplicate => "Duplicate",
        PageAction.Export => "ExportWithSubpages",
        PageAction.Info => "Info",
        PageAction.Schedule => "CalendarAssignMenu",
        PageAction.ReplaceFromFile => "ReplaceFromFile",
        PageAction.Select => "SelectMultiple",
        PageAction.Delete => "Delete",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>What can be done to chosen ones, from a dashboard's selection bar or the side panel's:
    /// the same list, in the same order. The dashboard adds its grouping after Move to.</summary>
    internal static IReadOnlyList<IReadOnlyList<PageSelectionAction>> SelectionMenu() =>
    [
        [PageSelectionAction.MoveTo],
        [PageSelectionAction.AddToFavorites, PageSelectionAction.RemoveFromFavorites],
        [PageSelectionAction.Rename, PageSelectionAction.AddTags],
        [PageSelectionAction.Export],
    ];

    internal static string HeaderKey(PageSelectionAction action) => action switch
    {
        PageSelectionAction.MoveTo => "MoveTo",
        PageSelectionAction.AddToFavorites => "MassSelectPinSelected",
        PageSelectionAction.RemoveFromFavorites => "MassSelectUnpinSelected",
        PageSelectionAction.Rename => "RenameSelected",
        PageSelectionAction.AddTags => "MassSelectAddTags",
        PageSelectionAction.Export => "SelectionExportSelected",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>A top-level page in a group: subpages carry their root's group but don't leave it alone.</summary>
    internal static bool CanLeaveGroup(Library.ILibraryDocument page) => page.GroupId.HasValue && page.ParentNoteId is null;

    /// <summary>A page's link, as page links in notes are written.</summary>
    internal static string PageLink(Guid id) => $"scriblucent-note://{id}";

    /// <summary>The page a link alone names (a page's or a block's link), or null.</summary>
    internal static Guid? LinkedPage(string? text)
        => Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == "scriblucent-note" && Guid.TryParse(uri.Host, out var id) ? id : null;
}
