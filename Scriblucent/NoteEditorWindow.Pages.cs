using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Models;
using Scriblucent.ViewModels;
using Scriblucent.Services;
using Scriblucent.Localization;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private MainViewModel? PageViewModel => (Application.Current?.MainWindow as MainWindow)?.DataContext as MainViewModel;
    private void AttachPageNavigation()
    {
        if (PageViewModel is { } vm) WeakEventManager<ITreeSource,PageTreeChangedEventArgs>.AddHandler(vm.Notes,nameof(ITreeSource.PageTreeChanged),PageNavigationChanged);
    }
    private void PageNavigationChanged(object? sender, PageTreeChangedEventArgs e) => RefreshPageNavigation();
    private void RefreshPageNavigation()
    {
        if (_isDisposed || _currentDocument is null || PageViewModel is not { } vm) return;
        var index = vm.Notes.PageHierarchy(); var id = _currentDocument.Id;
        if (!index.Notes.ContainsKey(id)) return;
        ShowFavorite(index.Notes[id].IsPinned);
        PageBreadcrumbs.Children.Clear();
        var ancestors = index.Ancestors(id); PageBreadcrumbs.Visibility = ancestors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        // Quiet text links (PageCrumbButtonStyle) between quiet separators.
        void Link(string title, Action action, string? icon = null)
        {
            // A page with an icon of its own shows it before its title, as in the tree and its tab.
            object content = title;
            if (icon is not null && Enum.TryParse<Scriblucent.Icons.AppIconKind>(icon, out var kind))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var glyph = new Scriblucent.Icons.AppIcon { Kind = kind, Width = 12, Height = 12, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                glyph.SetBinding(Control.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
                row.Children.Add(glyph); row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis });
                content = row;
            }
            var button = new Button { Content = content, ToolTip = title };
            button.SetResourceReference(StyleProperty,"PageCrumbButtonStyle");
            // The style draws its content as text; with an icon the content is drawn as it is.
            if (content is not string) button.ContentTemplate = null;
            button.Click += (_,_) => action(); PageBreadcrumbs.Children.Add(button);
        }
        void Separator()
        {
            var mark = new TextBlock { Text = "\u203a", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1,0,1,0) };
            mark.SetResourceReference(TextBlock.ForegroundProperty,"TextColorSecondary");
            PageBreadcrumbs.Children.Add(mark);
        }
        Link(LocalizationService.GetString("NotesDashboard"), () => { (Application.Current.MainWindow as MainWindow)?.EditorWorkspace.ShowPageNavigator(id); });
        if (ancestors.Count > 3)
        {
            Separator();
            var overflow = new Button { Content = "\u2026", ToolTip = string.Join(" / ",ancestors.Take(ancestors.Count-3).Select(n => n.Title)) };
            overflow.SetResourceReference(StyleProperty,"PageCrumbButtonStyle");
            overflow.Click += (_,_) => {
                var menu = new ContextMenu();
                foreach (var ancestor in ancestors.Take(ancestors.Count-3))
                { var item = new MenuItem { Header = ancestor.Title }; item.Click += (_,_) => (Application.Current.MainWindow as MainWindow)?.OpenNoteById(vm,ancestor.Id); menu.Items.Add(item); }
                overflow.ContextMenu = menu; menu.PlacementTarget = overflow; menu.IsOpen = true;
            };
            PageBreadcrumbs.Children.Add(overflow);
        }
        foreach (var parent in ancestors.TakeLast(3))
        {
            Separator();
            var host = Application.Current.MainWindow as MainWindow;
            Link(host?.EditorWorkspace.CurrentTitle(new(EditorDocumentKind.Note,parent.Id),parent.Title) ?? parent.Title, () => host?.OpenNoteById(vm,parent.Id), parent.Icon);
        }
        PageBreadcrumbs.ToolTip = string.Join(" / ",ancestors.Select(n => n.Title));
        var children = vm.Notes.OrderedPages().Where(n => n.ParentNoteId == id).ToList();
        _webEditor?.Post(new JsonObject { ["type"] = "pageNavigation", ["noteId"] = id.ToString(), ["documentGeneration"] = _webEditor.DocumentGeneration,
            ["label"] = LocalizationService.GetString("Subpages"), ["create"] = LocalizationService.GetString("NewSubpage"),
            ["all"] = string.Format(LocalizationService.GetString("ViewAllSubpages"),children.Count), ["count"] = children.Count,
            ["pages"] = new JsonArray(children.Take(5).Select(n => (JsonNode)new JsonObject { ["id"] = n.Id.ToString(), ["title"] = n.Title }).ToArray()) });
    }
    private void ShowFavorite(bool favorite)
    {
        var label = LocalizationService.GetString(favorite ? "RemoveFromFavorites" : "AddToFavorites");
        FavoriteButton.ToolTip = label; System.Windows.Automation.AutomationProperties.SetName(FavoriteButton, label);
        if (FavoriteButton.Content is Scriblucent.Icons.AppIcon star)
        {
            if (favorite) star.SetResourceReference(Control.ForegroundProperty, "AccentWarning");
            else star.ClearValue(Control.ForegroundProperty);
        }
    }

    private void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDocument is null || PageViewModel is not { } vm || vm.Notes.Find(_currentDocument.Id) is not { } page) return;
        vm.Notes.SetFavorite(page.Document.Id, !page.Document.IsPinned);
        ShowFavorite(page.Document.IsPinned);
    }

    /// <summary>The keyboard to the note's text.</summary>
    internal void FocusText() { if (!_isDisposed) _webEditor?.Focus(); }

    /// <summary>A new page's title, chosen, so typing names it.</summary>
    internal void FocusTitleForTyping()
    {
        if (_isDisposed) return;
        Keyboard.Focus(Bar.TitleBox); Bar.TitleBox.SelectAll();
    }

    private void NewSubpage()
    {
        if (_currentDocument is null || PageViewModel is not { } vm || Application.Current.MainWindow is not MainWindow host) return;
        try { var page = vm.Notes.CreateSubpage(_currentDocument.Id); host.EditorWorkspace.OpenNote(page); host.EditorWorkspace.Window?.FocusPageTitle(page.Document.Id); }
        catch (System.IO.IOException error) { ModernDialog.ShowError(GetDialogOwnerWindow(),LocalizationService.GetString("Error"),error.Message); }
    }
    private void AllSubpages()
    {
        if (_currentDocument is null || PageViewModel is not { } vm) return;
        (Application.Current.MainWindow as MainWindow)?.EditorWorkspace.ShowPageNavigator(_currentDocument.Id);
    }
}
