using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls.PageTree;

public partial class PageTreeView : IPageActionHost
{
    // ---- A page's menu (⋯ or a right click) --------------------------------------------------

    private PageRow? _menuRow;

    /// <summary>The page menu the dashboard's cards show too (<see cref="PageActionCatalog"/>).</summary>
    private void OpenMenu(PageRow row, FrameworkElement target, PlacementMode placement)
    {
        if (_vm is not { } vm || !row.IsPage) return;
        if (Kind != EditorDocumentKind.Note) { UiMotion.OpenContextMenu(ItemMenu(row, Kind), target, placement); return; }
        if (vm.FindNoteById(row.Id) is not { } page) return;
        _menuRow = row;
        PageActionMenu.Open(vm, this, page, target, placement);
    }

    // ---- The same for flashcards, a quiz or a mind map ----------------------------------------

    /// <summary>The menu its card on the dashboard shows (<see cref="PageActionCatalog.ItemMenu"/>).</summary>
    internal ContextMenu ItemMenu(PageRow row, EditorDocumentKind kind)
    {
        var page = _model?.Page(row.Id);
        return MenuOf(PageActionCatalog.ItemMenu(page?.GroupId is not null).Select(group => group.Select(action =>
            (action == PageAction.Delete && kind == EditorDocumentKind.Flashcards ? "DeleteFlashcardSet" : PageActionCatalog.HeaderKey(action, page?.IsPinned == true),
                true, (Action)(() => RunItem(action, row, kind))))));
    }

    /// <summary>What can be done to the chosen ones besides the bar's own buttons.</summary>
    internal ContextMenu ItemSelectionMenu(IReadOnlyList<Guid> chosen, EditorDocumentKind kind)
    {
        var pinned = chosen.Select(id => _model?.Page(id)).OfType<Services.ITreeItem>().Select(item => item.IsPinned).ToList();
        return MenuOf(PageActionCatalog.ItemSelectionMenu().Select(group => group.Select(action => (PageActionCatalog.HeaderKey(action),
            action switch { PageSelectionAction.AddToFavorites => pinned.Contains(false), PageSelectionAction.RemoveFromFavorites => pinned.Contains(true), _ => pinned.Count > 0 },
            (Action)(() => RunItems(action, chosen, kind))))));
    }

    private ContextMenu MenuOf(IEnumerable<IEnumerable<(string Key, bool Enabled, Action Run)>> groups)
    {
        var menu = new ContextMenu();
        foreach (var group in groups)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var (key, enabled, run) in group)
            {
                var item = new MenuItem { Header = LocalizationService.GetString(key), IsEnabled = enabled };
                // After the menu has closed and given the keyboard back.
                item.Click += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    try { run(); }
                    catch (System.IO.IOException error) { ShowError(error); }
                }, DispatcherPriority.Input);
                menu.Items.Add(item);
            }
        }
        return menu;
    }

    private void RunItem(PageAction action, PageRow row, EditorDocumentKind kind)
    {
        // The tab may have changed, or the document gone, while the menu was open.
        if (_vm is not { } vm || _model is not { } model || Kind != kind || vm.LibraryOf(kind) is not { } library || library.Find(row.Id) is not { } item) return;
        var owner = Window.GetWindow(this);
        switch (action)
        {
            case PageAction.Open: Activate(row, background: false); return;
            case PageAction.OpenInNewTab: Activate(row, background: true); return;
            case PageAction.Rename: BeginRename(row); return;
            case PageAction.Select: model.BeginSelecting(row.Id); return;
            case PageAction.Delete: Trash([row.Id]); return;
            case PageAction.Favorite: library.SetFavorites([row.Id], model.Page(row.Id)?.IsPinned != true); break;
            case PageAction.MoveTo:
                // A chosen one moves with the others chosen; any other, alone.
                var chosen = model.IsSelecting && model.Selected.Contains(row.Id);
                if (Views.PageMoveDialog.Show(vm, chosen ? model.Selected.ToList() : [row.Id], owner, kind) && chosen) EndChoosing();
                break;
            case PageAction.RemoveFromGroup: library.MoveItems([row.Id], group: null); break;
            case PageAction.Duplicate: library.DuplicateItems([row.Id]); break;
            case PageAction.Info: (Application.Current?.MainWindow as MainWindow)?.ShowItemInfo(item, owner); return;
            case PageAction.Schedule: (owner as EditorWorkspaceWindow)?.ShowSchedule(vm, item); return;
        }
        Refresh();
    }

    private void RunItems(PageSelectionAction action, IReadOnlyList<Guid> chosen, EditorDocumentKind kind)
    {
        if (_vm is not { } vm || Kind != kind || vm.LibraryOf(kind) is not { } library) return;
        switch (action)
        {
            case PageSelectionAction.MoveTo: if (Views.PageMoveDialog.Show(vm, chosen, Window.GetWindow(this), kind)) EndChoosing(); break;
            case PageSelectionAction.AddToFavorites: library.SetFavorites(chosen, true); break;
            case PageSelectionAction.RemoveFromFavorites: library.SetFavorites(chosen, false); break;
        }
        Refresh();
    }

    /// <summary>"New page", "New quiz"...: what a kind's New and its groups' + make.</summary>
    internal static string NewLabelKey(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => "NewFlashcardsAction", EditorDocumentKind.Quiz => "NewQuizAction",
        EditorDocumentKind.MindMap => "NewMindMapAction", _ => "NewPage"
    };

    /// <summary>A group header's +: a page there, or a new document of the kind listed, which is
    /// listed in the group once it is first saved.</summary>
    private void AddInGroup(PageRow row)
    {
        if (Kind == EditorDocumentKind.Note) { AddPageInGroup(row); return; }
        Workspace?.Create(Kind, row.Id == Guid.Empty ? null : row.Id);
        PageOpened?.Invoke(Guid.Empty);
    }

    Window? IPageActionHost.DialogOwner => Window.GetWindow(this);
    bool IPageActionHost.IsDashboard => false;
    void IPageActionHost.Changed() => Refresh();
    Task IPageActionHost.RunOperationAsync(Func<CancellationToken, IProgress<string>, Task> work) => work(CancellationToken.None, new Progress<string>());

    /// <summary>The selection bar's ⋯: what can be done to the chosen pages, as on the dashboard.</summary>
    internal void OpenSelectionMenu(FrameworkElement button)
    {
        if (_vm is not { } vm || _model is not { IsSelecting: true } model || model.Selected.Count == 0) return;
        UiMotion.OpenContextMenu(Kind == EditorDocumentKind.Note ? PageActionMenu.BuildSelection(vm, this, model.Selected.ToList()) : ItemSelectionMenu(model.Selected.ToList(), Kind), button, PlacementMode.Top);
    }

    bool IPageActionHost.RunOwn(PageAction action, NoteCardViewModel page, FrameworkElement target)
    {
        if (_vm is not { } vm || _model is not { } model) return true;
        var row = _menuRow is { } asked && asked.Id == page.Document.Id ? asked : model.Rows.FirstOrDefault(r => r.IsPage && r.Id == page.Document.Id);
        if (row is null) return true;
        switch (action)
        {
            case PageAction.Open: Activate(row, background: false); return true;
            case PageAction.OpenInNewTab: Activate(row, background: true); return true;
            case PageAction.NewSubpage: AddSubpage(row); return true;
            case PageAction.Icon: PickIcon(row); return true;
            case PageAction.Rename: BeginRename(row); return true;
            case PageAction.MoveTo:
                // A chosen page moves with the others chosen; any other page, alone.
                var chosen = model.IsSelecting && model.Selected.Contains(row.Id);
                var pages = chosen ? model.Selected.ToList() : [row.Id];
                // Moved, the chosen pages are done with, as after the bar's actions.
                if (Views.PageMoveDialog.Show(vm, pages, Window.GetWindow(this)) && chosen) EndChoosing();
                return true;
            case PageAction.Select: model.BeginSelecting(row.Id); return true;
            case PageAction.Delete: Trash([row.Id]); return true;
            default: return false;
        }
    }

    /// <summary>A group header's +: a page in that group, opened with its title ready to type.</summary>
    private void AddPageInGroup(PageRow row)
    {
        if (_vm is null) return;
        try
        {
            var page = _vm.CreatePageInGroup(row.Id == Guid.Empty ? null : row.Id);
            Refresh();
            Workspace?.OpenNote(page);
            Reveal(page.Document.Id);
            PageOpened?.Invoke(page.Document.Id);
            Workspace?.Window?.FocusPageTitle(page.Document.Id);
        }
        catch (System.IO.IOException error) { ShowError(error); }
    }

    /// <summary>A group header's ⋯: its colour, rename and disband, as on the dashboard.</summary>
    private void OpenGroupMenu(PageRow row, FrameworkElement target)
    {
        if (_vm is null || row.Id == Guid.Empty) return;
        UiMotion.OpenContextMenu(GroupActionMenu.Build(_vm, Kind, row.Id, Window.GetWindow(this)), target, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    /// <summary>A new page under this one, opened, its parent unfolded.</summary>
    private void AddSubpage(PageRow row)
    {
        if (_vm is null) return;
        try
        {
            var page = _vm.CreateSubpage(row.Id);
            Refresh();
            Workspace?.OpenNote(page);
            Reveal(page.Document.Id);
            PageOpened?.Invoke(page.Document.Id);
            Workspace?.Window?.FocusPageTitle(page.Document.Id);
        }
        catch (System.IO.IOException error) { ShowError(error); }
    }

    /// <summary>Pages (with their subpages) to the trash, once confirmed; undoable.</summary>
    private bool Trash(IReadOnlyCollection<Guid> pages)
    {
        if (_vm is null || pages.Count == 0) return false;
        if (_vm.LibraryOf(Kind) is { } library)
        {
            try { if (!MainViewModel.ConfirmTrash(Window.GetWindow(this), library, pages) || !library.TrashItems(pages)) return false; }
            catch (System.IO.IOException error) { ShowError(error); return false; }
            Refresh();
            return true;
        }
        if (!MainViewModel.ConfirmPageTrash(Window.GetWindow(this), _vm.PageBranchCount(pages), pages.Count)) return false;
        var done = _vm.TrashPages(pages);
        Refresh();
        return done;
    }

    /// <summary>The chosen pages to the trash; choosing ends only when they go.</summary>
    internal void TrashSelection()
    {
        if (_model is not { IsSelecting: true } model || model.Selected.Count == 0) return;
        if (Trash(model.Selected.ToList())) model.EndSelecting();
    }

    internal void DuplicateSelection()
    {
        if (_vm is null || _model is not { IsSelecting: true } model || model.Selected.Count == 0) return;
        try
        {
            var chosen = model.Selected.ToList();
            if (_vm.LibraryOf(Kind) is { } library) library.DuplicateItems(chosen); else _vm.DuplicatePages(chosen);
            model.EndSelecting(); Refresh();
        }
        catch (System.IO.IOException error) { ShowError(error); }
    }

    // ---- Rename in place ---------------------------------------------------------------------

    private TextBox? _renaming;
    private Border? _renameField;
    private PageRow? _renamingRow;

    private void BeginRename(PageRow row)
    {
        if (_vm is null || _model is null || _over is null || !row.IsPage) return;
        EndRename(commit: true);
        HideHover(animate: false);
        List.ScrollIntoView(row);
        List.UpdateLayout();
        if (Bounds(row) is not { } bounds) return;
        // From the title as its tab shows it (typed there, perhaps not yet saved), else as saved.
        var box = new TextBox { Text = _model.LiveTitleOf(row.Id) ?? _model.Page(row.Id)?.Title ?? row.Title, VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "EmbeddedFieldTextBoxStyle");
        var field = new Border { Child = box, Height = 26, Padding = new Thickness(4, 0, 4, 0), BorderThickness = new Thickness(1) };
        field.SetResourceReference(Border.BackgroundProperty, "InputSurface");
        field.SetResourceReference(Border.BorderBrushProperty, "AccentRimBrush");
        field.SetResourceReference(Border.CornerRadiusProperty, "Radius.Control");
        var indent = row.Kind == PageRowKind.Page ? Math.Min(row.Depth, 12) * 16 : 0;
        var left = bounds.Left + indent + 48 - 2;
        var at = List.TranslatePoint(new Point(left, bounds.Top + 3), _over);
        Canvas.SetLeft(field, at.X); Canvas.SetTop(field, at.Y);
        field.Width = Math.Max(60, bounds.Right - 14 - left);
        _over.Children.Add(field);
        _renaming = box; _renameField = field; _renamingRow = row;
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { EndRename(commit: true); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndRename(commit: false); e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => { if (ReferenceEquals(_renaming, box)) EndRename(commit: true); };
        box.Loaded += (_, _) => { Keyboard.Focus(box); box.SelectAll(); };
    }

    private void EndRename(bool commit)
    {
        if (_renaming is not { } box || _renamingRow is not { } row) return;
        var hadFocus = box.IsKeyboardFocusWithin;
        _renaming = null; _renamingRow = null;
        _over?.Children.Remove(_renameField);
        _renameField = null;
        if (commit && _vm is not null)
        {
            try { if (_vm.LibraryOf(Kind) is { } library) library.RenameItem(row.Id, box.Text); else _vm.RenamePage(row.Id, box.Text); }
            catch (System.IO.IOException error) { ShowError(error); }
            Refresh();
        }
        if (hadFocus) Keyboard.Focus(List);
    }

    // ---- A page's icon -----------------------------------------------------------------------

    /// <summary>The icon card beside the row, under its icon.</summary>
    private void PickIcon(PageRow row)
    {
        if (_vm is not { } vm || Face(Container(row)) is not { } face) return;
        var indent = row.Kind == PageRowKind.Page ? Math.Min(row.Depth, 12) * 16 : 0;
        PageIconCard.Show(face, indent + 8, 2, kind =>
        {
            try { vm.SetPageIcon(row.Id, kind?.ToString()); Refresh(); }
            catch (System.IO.IOException error) { ShowError(error); }
        });
    }
}
