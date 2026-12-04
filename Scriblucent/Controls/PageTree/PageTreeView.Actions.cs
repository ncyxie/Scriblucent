using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls.PageTree;

public partial class PageTreeView
{
    // ---- A page's menu (⋯ or a right click) --------------------------------------------------

    private void OpenMenu(PageRow row, UIElement target, PlacementMode placement)
    {
        if (_vm is not { } vm || _model is not { } model || !row.IsPage) return;
        var menu = new ContextMenu();
        void Add(string key, Action action)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) when (error is System.IO.IOException or InvalidOperationException) { ShowError(error); }
            };
            menu.Items.Add(item);
        }
        Add("OpenInNewTab", () => Activate(row, background: true));
        Add("NewSubpage", () => AddSubpage(row));
        var favorite = vm.FindNoteById(row.Id)?.Document.IsPinned == true;
        Add(favorite ? "RemoveFromFavorites" : "AddToFavorites", () => { vm.TreeSetFavorite(row.Id, !favorite); Refresh(); });
        Add("PageIconMenu", () => Later(() => PickIcon(row)));
        Add("RenameApply", () => Later(() => BeginRename(row)));
        // A chosen page moves with the others chosen; any other page, alone.
        Add("MoveTo", () => Later(() =>
        {
            var chosen = Model is { IsSelecting: true } tree && tree.Selected.Contains(row.Id);
            var pages = chosen ? Model!.Selected.ToList() : [row.Id];
            // Moved, the chosen pages are done with, as after the bar's actions.
            if (Views.PageMoveDialog.Show(vm, pages, Window.GetWindow(this)) && chosen) EndChoosing();
        }));
        Add("Duplicate", () => { vm.DuplicatePages([row.Id]); Refresh(); });
        Add("ExportWithSubpages", () => Export(row));
        menu.Items.Add(new Separator());
        Add("SelectMultiple", () => model.BeginSelecting(row.Id));
        Add("Delete", () => Trash([row.Id]));
        UiMotion.OpenContextMenu(menu, target, placement);
    }

    /// <summary>After the menu has closed and given the keyboard back.</summary>
    private void Later(Action action) => Dispatcher.BeginInvoke(action, DispatcherPriority.Input);

    private async void Export(PageRow row)
    {
        if (_vm is null) return;
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Scriblucent pages|*.zip", FileName = SelectionExportService.SafeName(row.Title) + ".zip" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        try { await _vm.ExportPageBranchAsync(row.Id, picker.FileName); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException) { ShowError(error); }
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
        if (!MainViewModel.ConfirmPageTrash(Window.GetWindow(this), _vm.PageBranchCount(pages), pages.Count)) return false;
        var done = _vm.TreeTrash(pages);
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
        try { _vm.DuplicatePages(model.Selected.ToList()); model.EndSelecting(); Refresh(); }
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
        var box = new TextBox { Text = _model.Page(row.Id)?.Title ?? row.Title, VerticalContentAlignment = VerticalAlignment.Center };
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
            try { _vm.TreeRename(row.Id, box.Text); }
            catch (System.IO.IOException error) { ShowError(error); }
            Refresh();
        }
        if (hadFocus) Keyboard.Focus(List);
    }

    // ---- A page's icon -----------------------------------------------------------------------

    private Popup? _iconCard;

    /// <summary>A small card of icons beside the row (the menu's own card), with "Default".</summary>
    private void PickIcon(PageRow row)
    {
        if (_vm is null || Face(Container(row)) is not { } face) return;
        if (_iconCard is not null) _iconCard.IsOpen = false;
        var style = (Style)FindResource("PageMiniButtonStyle");
        var grid = new WrapPanel { Width = 8 * 32 };
        Popup? card = null;
        void Choose(AppIconKind? kind)
        {
            card!.IsOpen = false;
            try { _vm.TreeSetIcon(row.Id, kind?.ToString()); Refresh(); }
            catch (System.IO.IOException error) { ShowError(error); }
        }
        foreach (var kind in MindMapNodeIconCatalog.PickerKinds)
        {
            var button = new Button { Style = style, Width = 32, Height = 32, Content = new AppIcon { Kind = kind, Width = 16, Height = 16 }, ToolTip = kind.ToString() };
            button.SetResourceReference(ForegroundProperty, "TextColor");
            button.Click += (_, _) => Choose(kind);
            grid.Children.Add(button);
        }
        var reset = new Button { Style = style, Width = double.NaN, Height = 30, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0),
            Content = new TextBlock { Text = LocalizationService.GetString("DefaultIcon"), Margin = new Thickness(8, 0, 8, 0) } };
        reset.Click += (_, _) => Choose(null);
        var stack = new StackPanel { Margin = new Thickness(4) };
        stack.Children.Add(grid); stack.Children.Add(reset);
        var surface = new SurfaceMaterialBorder { BorderThickness = new Thickness(1), Child = stack };
        SurfaceMaterial.SetKind(surface, SurfaceMaterialKind.Raised);
        surface.SetResourceReference(Border.BackgroundProperty, "CardBackground");
        surface.SetResourceReference(Border.BorderBrushProperty, "PopupBorder");
        surface.SetResourceReference(Border.CornerRadiusProperty, "Radius.Card");
        var layers = new Grid { UseLayoutRounding = true };
        layers.Children.Add(new BakedElevationLayer { Kind = BakedElevationLayer.ElevationKind.PopupCard });
        layers.Children.Add(surface);
        var indent = row.Kind == PageRowKind.Page ? Math.Min(row.Depth, 12) * 16 : 0;
        card = new Popup
        {
            Child = new Border { Padding = new Thickness(32), Child = layers }, AllowsTransparency = true, StaysOpen = false,
            PlacementTarget = face, Placement = PlacementMode.Bottom, HorizontalOffset = indent + 8 - 32, VerticalOffset = -32 + 2,
        };
        card.Closed += (_, _) => { if (ReferenceEquals(_iconCard, card)) _iconCard = null; };
        _iconCard = card;
        card.IsOpen = true;
    }
}
