using System.Reflection;
using System.Windows.Threading;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;
[Collection("Layout reveal")]
public class NotePageOperationsTests
{
    private static void Run(Action<MainViewModel,string> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(),"Scriblucent-pages-test-"+Guid.NewGuid()); Directory.CreateDirectory(folder);
            var cache = typeof(AppSettingsService).GetField("_cachedSettings",BindingFlags.Static|BindingFlags.NonPublic)!;
            AppSettingsService.Flush(); var previous = cache.GetValue(null); var oldDirectory = AppSettingsService.SettingsDirectoryOverride;
            MainViewModel? vm = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                AppSettingsService.SettingsDirectoryOverride = Path.Combine(folder,"settings");
                var settings = new AppSettings { EnableAutoSave = false,EnableAiFeatures = false }; cache.SetValue(null,settings);
                vm = new MainViewModel(settings,false,false) { PersistenceDirectoryOverride = Path.Combine(folder,"library") };
                test(vm,folder);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                vm?.SaveNotes(); vm?.FinishSaving(TimeSpan.FromSeconds(5)); AppSettingsService.Flush();
                AppSettingsService.SettingsDirectoryOverride = oldDirectory; cache.SetValue(null,previous);
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(40)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    [Fact] public void Favorites_lead_the_pages_with_the_pinned_pages_also_in_their_place() => Run((vm,_) =>
    {
        var root = vm.CreateNoteForEditor(); root.Document.Title = "Root";
        var child = vm.CreateSubpage(root.Document.Id); child.Document.Title = "Child";
        var tree = new PageTreeModel(vm); tree.Attach();
        try
        {
            Assert.DoesNotContain(tree.Rows, r => r.Kind == PageRowKind.FavoritesHeader);

            child.TogglePinCommand.Execute(null);
            tree.Reveal(child.Document.Id); tree.Refresh();
            Assert.Equal(PageRowKind.FavoritesHeader, tree.Rows[0].Kind);
            Assert.True(tree.Rows[1].Kind == PageRowKind.Favorite && tree.Rows[1].Id == child.Document.Id);
            Assert.Contains(tree.Rows, r => r.Kind == PageRowKind.Page && r.Id == child.Document.Id);
            // One page, however many times it is listed.
            tree.SelectAll(); Assert.Equal(2, tree.Selected.Count); tree.EndSelecting();

            tree.Search("Child"); tree.Refresh();
            Assert.DoesNotContain(tree.Rows, r => r.Kind is PageRowKind.FavoritesHeader or PageRowKind.Favorite);
            tree.Search(""); child.TogglePinCommand.Execute(null); tree.Refresh();
            Assert.DoesNotContain(tree.Rows, r => r.Kind is PageRowKind.FavoritesHeader or PageRowKind.Favorite);
        }
        finally { tree.Detach(); }
    });

    [Fact] public void Dashboard_lists_top_level_pages_while_search_and_tags_reach_every_depth() => Run((vm,_) =>
    {
        // Notion-like: the workspace lists top-level pages; a subpage lives inside its parent.
        var root = vm.CreateNoteForEditor(); root.Document.Title = "Root";
        var child = vm.CreateSubpage(root.Document.Id); child.Document.Title = "Needle child"; child.Document.Tags = ["biology"];
        bool Card(NoteCardViewModel note) => vm.NotesView.Cast<NoteCardViewModel>().Contains(note);
        Assert.True(Card(root)); Assert.False(Card(child));

        var shows = typeof(MainViewModel).GetMethod("ShowsOnDashboard", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(NoteCardViewModel)])!;
        var showsOffThread = typeof(MainViewModel).GetMethod("ShowsOnDashboard", BindingFlags.Static | BindingFlags.NonPublic, [typeof(NoteCardViewModel), typeof(HashSet<string>)])!;
        Assert.False((bool)showsOffThread.Invoke(null, [child, new HashSet<string>()])!);
        Assert.True((bool)showsOffThread.Invoke(null, [child, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "biology" }])!);
        vm.SearchQuery = "Needle"; Assert.True((bool)shows.Invoke(vm, [child])!);
        vm.SearchQuery = ""; Assert.False((bool)shows.Invoke(vm, [child])!);

        // Moved to the top level it gets its card; nested again it leaves the grid.
        Assert.True(vm.MovePage(child.Document.Id, null)); Assert.True(Card(child));
        Assert.True(vm.MovePage(child.Document.Id, root.Document.Id)); Assert.False(Card(child));

        // In a group, the same: the group's cards are its top-level pages.
        var group = Guid.NewGuid();
        Assert.True(vm.MovePage(root.Document.Id, null, group));
        var cards = vm.NoteGroups.Single(g => g.GroupId == group).Notes;
        Assert.Contains(root, cards); Assert.DoesNotContain(child, cards);
    });

    [Fact] public void Moving_branch_persists_group_and_parent_and_editor_save_cannot_undo_move() => Run((vm,_) =>
    {
        var root = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(root.Document.Id); var grandchild = vm.CreateSubpage(child.Document.Id);
        var target = vm.CreateNoteForEditor(); target.Document.GroupId = Guid.NewGuid();
        var stale = EditorHosting.Clone(child.Document);
        Assert.True(vm.MovePage(child.Document.Id,target.Document.Id));
        Assert.Equal(target.Document.GroupId,grandchild.Document.GroupId);
        stale.Title = "Edited draft"; Assert.True(vm.CommitEditorNote(child,stale));
        Assert.Equal(target.Document.Id,child.Document.ParentNoteId); Assert.Equal(target.Document.GroupId,child.Document.GroupId);
        Assert.False(vm.MovePage(target.Document.Id,grandchild.Document.Id));
    });
    [Fact] public void Trash_guards_entire_branch_and_restoring_child_restores_ancestors_without_siblings() => Run((vm,_) =>
    {
        var root = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(root.Document.Id); var sibling = vm.CreateSubpage(root.Document.Id);
        IReadOnlyList<EditorDocumentKey>? checkedKeys = null;
        vm.EditorRemovalGuard = keys => { checkedKeys = keys; return false; };
        Assert.False(vm.TrashPageBranch(root.Document.Id)); Assert.Equal(3,vm.Notes.Count); Assert.Equal(3,checkedKeys!.Count);
        vm.EditorRemovalGuard = _ => true; Assert.True(vm.TrashPageBranch(root.Document.Id)); Assert.Empty(vm.Notes);
        vm.RestoreNote(child); Assert.Contains(root,vm.Notes); Assert.Contains(child,vm.Notes); Assert.Contains(sibling,vm.TrashedNotes);
        Assert.Equal(root.Document.Id,child.Document.ParentNoteId);
    });
    [Fact] public void Move_failure_restores_parent_and_group() => Run((vm,folder) =>
    {
        var root = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(root.Document.Id); var target = vm.CreateNoteForEditor();
        vm.SaveNotes(); vm.FinishSaving(TimeSpan.FromSeconds(5));
        var blocker = Path.Combine(folder,"blocker"); File.WriteAllText(blocker,"not a directory"); vm.PersistenceDirectoryOverride = blocker;
        Assert.True(vm.MovePage(child.Document.Id,target.Document.Id)); Assert.True(vm.FinishSaving(TimeSpan.FromSeconds(5))); Assert.Equal(root.Document.Id,child.Document.ParentNoteId);
        vm.PersistenceDirectoryOverride = Path.Combine(folder,"library");
    });
    [Fact] public void Single_package_import_detaches_external_parent() => Run((vm,_) =>
    {
        var root = vm.CreateNoteForEditor(); var imported = new NoteDocument { ParentNoteId = root.Document.Id };
        vm.AddImportedNotes([imported]); Assert.Null(imported.ParentNoteId);
    });

    [Fact] public void Pages_view_realizes_only_viewport_rows_for_twenty_thousand_pages() => Run((vm,_) =>
    {
        var cards = Enumerable.Range(0,20_000).Select(i => new NoteCardViewModel(new NoteDocument { Title = "Page " + i },_=>{},_=>{},_=>{},_=>{})).ToList();
        ((BulkObservableCollection<NoteCardViewModel>)vm.Notes).AddRange(cards);
        var control = new Scriblucent.Controls.PageTree.PageTreeView { DataContext = vm };
        var window = new System.Windows.Window { Width = 600,Height = 400,ShowInTaskbar = false };
        // The tree is styled from the app's theme, as the sidebar is.
        foreach (var resource in new[] { "Tokens","LightTheme","Generic","Controls/Chrome","Controls/Buttons","Controls/Sidebar" }) window.Resources.MergedDictionaries.Add(ControlTestResources.Load(resource));
        window.Content = control;
        try
        {
            window.Show(); window.UpdateLayout();
            var list = (System.Windows.Controls.ListBox)control.FindName("List");
            // Twenty thousand pages under the Ungrouped header.
            Assert.Equal(20_001,list.Items.Count);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(1000));
            Assert.All(cards,c => Assert.Null(c.Document.CardPreview));
            window.Content = null;
            var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue=false,DispatcherPriority.ApplicationIdle); Dispatcher.PushFrame(frame);
            Assert.All(cards,c => Assert.Null(c.Document.CardPreview));
        }
        finally { window.Close(); }
    });

    [Fact] public void Tree_selection_and_search_do_not_depend_on_dashboard_filters() => Run((vm,_) =>
    {
        var root=vm.CreateNoteForEditor();root.Document.Title="Root";
        var child=vm.CreateSubpage(root.Document.Id);child.Document.Title="Needle";
        var tree=new PageTreeModel(vm);tree.Attach();
        try
        {
            tree.Reveal(child.Document.Id);tree.Refresh();
            tree.BeginSelecting(child.Document.Id);Assert.Single(tree.Selected);Assert.False(vm.DashboardSelection.IsActive);
            tree.Search("Needle");tree.Refresh();Assert.Contains(tree.Rows,r=>r.Kind==PageRowKind.Page&&r.Id==root.Document.Id);
            var row=tree.Rows.First(r=>r.Id==child.Document.Id);tree.Refresh();Assert.Same(row,tree.Rows.First(r=>r.Id==child.Document.Id));
            tree.EndSelecting();Assert.Empty(tree.Selected);
        }
        finally { tree.Detach(); }
        Assert.False(EditorWorkspaceWindow.CanPinPages(1080));Assert.True(EditorWorkspaceWindow.CanPinPages(1400));
    });
}
