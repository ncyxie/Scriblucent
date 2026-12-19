namespace Scriblucent.ViewModels;

/// <summary>What can be done to a page, from its card on the dashboard or its row in the pages tree.</summary>
internal enum PageAction
{
    Open, OpenInNewTab, NewSubpage,
    Favorite, CopyLink, Icon, Rename, MoveTo, RemoveFromGroup, Duplicate,
    Export, Info, Schedule, ReplaceFromFile,
    Select,
    Delete,
}

/// <summary>What can be done to several chosen pages at once.</summary>
internal enum PageSelectionAction { MoveTo, AddToFavorites, RemoveFromFavorites, Rename, AddTags, Export }

/// <summary>
/// A page's menu, one list for both views: the dashboard's card and the pages tree's row offer the
/// same actions, named the same, in the same order, so neither drifts from the other.
/// </summary>
internal static class PageActionCatalog
{
    /// <param name="grouped">A top-level page in a group (it can leave it).</param>
    /// <param name="onDashboard">Replace from file is the dashboard's: the editor has its own.</param>
    internal static IReadOnlyList<IReadOnlyList<PageAction>> Menu(bool grouped, bool onDashboard)
    {
        var edit = new List<PageAction> { PageAction.Favorite, PageAction.CopyLink, PageAction.Icon, PageAction.Rename, PageAction.MoveTo };
        if (grouped) edit.Add(PageAction.RemoveFromGroup);
        edit.Add(PageAction.Duplicate);
        var about = new List<PageAction> { PageAction.Export, PageAction.Info, PageAction.Schedule };
        if (onDashboard) about.Add(PageAction.ReplaceFromFile);
        return
        [
            [PageAction.Open, PageAction.OpenInNewTab, PageAction.NewSubpage],
            edit,
            about,
            [PageAction.Select],
            [PageAction.Delete],
        ];
    }

    /// <summary>The same for flashcards, a quiz or a mind map, as their dashboards' cards offer it:
    /// without what only a page has (subpages, an icon, links to it, its export).</summary>
    internal static IReadOnlyList<IReadOnlyList<PageAction>> ItemMenu(bool grouped)
    {
        var edit = new List<PageAction> { PageAction.Favorite, PageAction.Rename, PageAction.MoveTo };
        if (grouped) edit.Add(PageAction.RemoveFromGroup);
        edit.Add(PageAction.Duplicate);
        return [[PageAction.Open, PageAction.OpenInNewTab], edit, [PageAction.Info, PageAction.Schedule], [PageAction.Select], [PageAction.Delete]];
    }

    /// <summary>What can be done to several of them from the panel's ⋯ (copies and Delete have buttons).</summary>
    internal static IReadOnlyList<IReadOnlyList<PageSelectionAction>> ItemSelectionMenu() =>
        [[PageSelectionAction.MoveTo], [PageSelectionAction.AddToFavorites, PageSelectionAction.RemoveFromFavorites]];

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

    /// <summary>What can be done to chosen pages, from the dashboard's selection bar or the pages
    /// tree's: the same list, in the same order. The dashboard adds its grouping after Move to.</summary>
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
    internal static bool IsGroupedPage(Models.NoteDocument page) => page.GroupId.HasValue && page.ParentNoteId is null;

    /// <summary>A page's link, as page links in notes are written.</summary>
    internal static string PageLink(Guid id) => $"scriblucent-note://{id}";

    /// <summary>The page a link alone names (a page's or a block's link), or null.</summary>
    internal static Guid? LinkedPage(string? text)
        => Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == "scriblucent-note" && Guid.TryParse(uri.Host, out var id) ? id : null;
}
