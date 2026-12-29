using System.Reflection;
using System.Windows.Threading;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>The pages tree's actions and what the tree is told: one path per action, undone and
/// redone from the tree, and a note's text saved alone never re-reading the whole tree.</summary>
[Collection("Layout reveal")]
public class PageActionsTests
{
    /// <summary>The pages made to set a test up are steps too: forgotten, the test's own steps are all there is.</summary>
    private static void Settled(MainViewModel vm) => LibraryKit.ForgetSteps(vm.Notes.History);

    internal static void Run(Action<MainViewModel, string> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "Scriblucent-page-actions-" + Guid.NewGuid()); Directory.CreateDirectory(folder);
            var cache = typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!;
            AppSettingsService.Flush(); var previous = cache.GetValue(null); var oldDirectory = AppSettingsService.SettingsDirectoryOverride;
            MainViewModel? vm = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                AppSettingsService.SettingsDirectoryOverride = Path.Combine(folder, "settings");
                var settings = new AppSettings { EnableAiFeatures = false }; cache.SetValue(null, settings);
                vm = new MainViewModel(settings, false, false) { PersistenceDirectoryOverride = Path.Combine(folder, "library") };
                test(vm, folder);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                vm?.Notes.Save(); vm?.FinishSaving(TimeSpan.FromSeconds(5)); AppSettingsService.Flush();
                AppSettingsService.SettingsDirectoryOverride = oldDirectory; cache.SetValue(null, previous);
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(40)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static List<PageTreeChangedEventArgs> Listen(MainViewModel vm)
    {
        var heard = new List<PageTreeChangedEventArgs>();
        ((ITreeSource)vm.Notes).PageTreeChanged += (_, e) => heard.Add(e);
        return heard;
    }

    private static NoteDocument Edited(NoteCardViewModel page, Action<NoteDocument> change)
    {
        var snapshot = EditorHosting.Clone(page.Document);
        change(snapshot);
        return snapshot;
    }

    [Fact] public void A_note_saved_from_its_editor_tells_the_tree_only_what_it_shows_changed() => Run((vm, _) =>
    {
        vm.Notes.SortKey = "title-asc";
        var page = vm.Notes.AddNew(); page.Document.Title = "Cells";
        vm.Notes.Save(); vm.FinishSaving(TimeSpan.FromSeconds(5));
        var heard = Listen(vm);

        // Text alone, sorted by title: nothing the tree shows.
        Assert.True(vm.Notes.CommitFromEditor(Edited(page, d => { d.Content = "<p>Mitosis</p>"; d.LastModified = DateTime.Now.AddMinutes(1); })));
        Assert.Empty(heard);

        // Its title: the tree hears of that page alone.
        Assert.True(vm.Notes.CommitFromEditor(Edited(page, d => d.Title = "Cell biology")));
        Assert.Single(heard); Assert.Equal([page.Document.Id], heard[0].Pages!);

        // Sorted by when pages changed, the same text edit moves the page among its siblings.
        vm.Notes.SortKey = "last-modified-desc"; heard.Clear();
        Assert.True(vm.Notes.CommitFromEditor(Edited(page, d => { d.Content = "<p>Meiosis</p>"; d.LastModified = DateTime.Now.AddMinutes(2); })));
        Assert.Single(heard); Assert.Equal([page.Document.Id], heard[0].Pages!);
    });

    [Fact] public void A_dashboard_save_that_changes_nothing_the_tree_shows_raises_nothing() => Run((vm, _) =>
    {
        vm.Notes.SortKey = "title-asc";
        var page = vm.Notes.AddNew(); vm.Notes.Save(); vm.FinishSaving(TimeSpan.FromSeconds(5));
        var heard = Listen(vm);
        page.Document.Content = "<p>Only text.</p>"; vm.Notes.Save(); vm.FinishSaving(TimeSpan.FromSeconds(5));
        Assert.Empty(heard);
        page.Document.ParentNoteId = null; page.Document.IsPinned = true; vm.Notes.Save(); vm.FinishSaving(TimeSpan.FromSeconds(5));
        Assert.Single(heard); Assert.Null(heard[0].Pages);
        var version = ((ITreeSource)vm.Notes).PageTreeVersion;
        vm.Notes.SortKey = "title-desc";
        Assert.True(((ITreeSource)vm.Notes).PageTreeVersion > version);
    });

    [Fact] public void The_editor_keeps_an_icon_set_from_the_tree() => Run((vm, _) =>
    {
        var page = vm.Notes.AddNew();
        var working = EditorHosting.Clone(page.Document);
        Assert.True(vm.Notes.SetPageIcon(page.Document.Id, "Star"));
        Assert.True(vm.Notes.CommitFromEditor(working));
        Assert.Equal("Star", page.Document.Icon);
    });

    [Fact] public void A_move_in_the_tree_is_undone_with_its_order_and_sort_and_redone() => Run((vm, _) =>
    {
        vm.Notes.SortKey = "last-modified-desc";
        var first = vm.Notes.AddNew(); var second = vm.Notes.AddNew(); var child = vm.Notes.CreateSubpage(first.Document.Id); Settled(vm);
        Assert.True(vm.Notes.MovePage(child.Document.Id, null, anchor: second.Document.Id, after: true));
        Assert.Null(child.Document.ParentNoteId); Assert.Equal("manual", vm.Notes.SortKey);

        Assert.True(vm.Notes.History.Undo());
        Assert.Equal(first.Document.Id, child.Document.ParentNoteId); Assert.Equal("last-modified-desc", vm.Notes.SortKey);
        Assert.False(vm.Notes.History.CanUndo); Assert.True(vm.Notes.History.CanRedo);

        Assert.True(vm.Notes.History.Redo());
        Assert.Null(child.Document.ParentNoteId); Assert.Equal("manual", vm.Notes.SortKey);
        Assert.True(vm.Notes.History.CanUndo);
    });

    [Fact] public void Nesting_a_whole_selection_is_undone_as_one_step() => Run((vm, _) =>
    {
        var target = vm.Notes.AddNew(); var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var under = vm.Notes.CreateSubpage(a.Document.Id);
        Assert.True(vm.Notes.MovePage(a.Document.Id, target.Document.Id, selection: new HashSet<Guid> { a.Document.Id, b.Document.Id, under.Document.Id }));
        Assert.Equal(target.Document.Id, a.Document.ParentNoteId); Assert.Equal(target.Document.Id, b.Document.ParentNoteId);
        Assert.Equal(a.Document.Id, under.Document.ParentNoteId);
        Assert.True(vm.Notes.History.Undo());
        Assert.Null(a.Document.ParentNoteId); Assert.Null(b.Document.ParentNoteId); Assert.Equal(a.Document.Id, under.Document.ParentNoteId);
    });

    [Fact] public void Pages_trashed_in_the_tree_come_back_with_their_subpages() => Run((vm, _) =>
    {
        var root = vm.Notes.AddNew(); var child = vm.Notes.CreateSubpage(root.Document.Id); var other = vm.Notes.AddNew();
        Assert.True(vm.Notes.TrashItems([root.Document.Id]));
        Assert.DoesNotContain(root, vm.Notes.Items); Assert.DoesNotContain(child, vm.Notes.Items); Assert.Contains(other, vm.Notes.Items);
        Assert.True(vm.Notes.History.Undo());
        Assert.Contains(root, vm.Notes.Items); Assert.Contains(child, vm.Notes.Items); Assert.Equal(root.Document.Id, child.Document.ParentNoteId);
        Assert.True(vm.Notes.History.Redo());
        Assert.DoesNotContain(root, vm.Notes.Items); Assert.DoesNotContain(child, vm.Notes.Items);
    });

    [Fact] public void What_went_to_the_trash_is_told_and_can_be_undone_while_it_is_the_last_thing_done() => Run((vm, _) =>
    {
        var root = vm.Notes.AddNew(); vm.Notes.CreateSubpage(root.Document.Id); var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); Settled(vm);
        Assert.True(vm.Notes.RenameItem(root.Document.Id, "Cells")); Assert.True(vm.Notes.RenameItem(a.Document.Id, "Plans")); Settled(vm);
        var told = new List<Scriblucent.Library.TrashedStep>(); vm.MovedToTrash += told.Add;

        Assert.True(vm.Notes.TrashItems([a.Document.Id])); var one = Assert.Single(told);
        Assert.Equal("Plans", one.What); Assert.True(one.CanUndo);
        Assert.True(vm.Notes.TrashItems([root.Document.Id])); Assert.Equal("Cells · +1 subpage", told[^1].What);
        // Another thing done since: undo would take back that one.
        Assert.False(one.CanUndo); Assert.True(told[^1].CanUndo);
        Assert.True(told[^1].History.Undo()); Assert.False(told[^1].CanUndo); Assert.Contains(root, vm.Notes.Items);
        // The one before is the latest again; done again by redo, nothing is told anew.
        Assert.True(one.CanUndo); Assert.True(vm.Notes.History.Redo()); Assert.Equal(2, told.Count);

        Assert.True(vm.Notes.History.Undo()); Assert.True(vm.Notes.History.Undo()); Settled(vm);
        Assert.True(vm.Notes.TrashItems([a.Document.Id, b.Document.Id])); Assert.Equal("2 pages", told[^1].What);
    });

    private static TrashItemViewModel Trashed(MainViewModel vm, NoteCardViewModel page) => vm.TrashedItems.First(i => i.Id == page.Document.Id);

    [Fact] public void Several_pages_restored_from_the_trash_come_with_their_subpages_and_parents() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var underA = vm.Notes.CreateSubpage(a.Document.Id);
        var b = vm.Notes.AddNew(); var underB = vm.Notes.CreateSubpage(b.Document.Id);
        Assert.True(vm.Notes.TrashItems([a.Document.Id, b.Document.Id]));
        // One by its top page, the other by its subpage.
        vm.RestoreTrashItems([Trashed(vm, a), Trashed(vm, underB)]);
        Assert.Empty(vm.Notes.Trash);
        Assert.Equal(a.Document.Id, underA.Document.ParentNoteId); Assert.Equal(b.Document.Id, underB.Document.ParentNoteId);
        Assert.All(new[] { a, underA, b, underB }, page => { Assert.Contains(page, vm.Notes.Items); Assert.False(page.Document.IsDeleted); });
    });

    [Fact] public void A_restore_is_undone_into_the_trash_as_it_was_and_redone() => Run((vm, _) =>
    {
        var root = vm.Notes.AddNew(); var child = vm.Notes.CreateSubpage(root.Document.Id); vm.Notes.AddNew();
        Assert.True(vm.Notes.TrashItems([root.Document.Id]));
        var deleted = DateTime.UtcNow.AddDays(-12); root.Document.DeletedAt = deleted;
        vm.RestoreTrashItem(Trashed(vm, root));
        Assert.Contains(child, vm.Notes.Items);
        Assert.True(vm.Notes.History.Undo());
        Assert.Equal(2, vm.Notes.Trash.Count); Assert.Equal(deleted, root.Document.DeletedAt); Assert.True(root.Document.IsDeleted);
        Assert.True(vm.Notes.History.Redo());
        Assert.Empty(vm.Notes.Trash); Assert.Equal(root.Document.Id, child.Document.ParentNoteId);
        // And back past it: the restore, then the delete before it.
        Assert.True(vm.Notes.History.Undo()); Assert.True(vm.Notes.History.Undo());
        Assert.Contains(root, vm.Notes.Items); Assert.Contains(child, vm.Notes.Items);
    });

    [Fact] public void The_trash_lists_a_page_with_its_subpages_and_where_it_was() => Run((vm, _) =>
    {
        var home = vm.Notes.AddNew(); home.Document.Title = "Biology";
        var cells = vm.Notes.CreateSubpage(home.Document.Id); cells.Document.Title = "Cells";
        var membranes = vm.Notes.CreateSubpage(cells.Document.Id); membranes.Document.Title = "Membranes";
        var other = vm.Notes.AddNew(); other.Document.Title = "Other";
        Assert.True(vm.Notes.TrashItems([cells.Document.Id, other.Document.Id]));
        var all = (LazyTrashItemList)vm.TrashedItems;
        var listed = all.Filter(EditorDocumentKind.Note, "");
        Assert.Equal(new[] { "Cells", "Other" }, listed.Select(i => i.Title).Order());
        Assert.Equal(listed.Count, all.Filter(null, "").Count);
        var row = listed.First(i => i.Title == "Cells");
        Assert.Equal("Biology", row.Place); Assert.Equal(1, row.Subpages); Assert.True(row.HasSubpages);
        Assert.Equal(("", 0), listed.First(i => i.Title == "Other") is var top ? (top.Place, top.Subpages) : default);
        // Looked at again with nothing deleted since: the same rows, with the words of now.
        vm.Notes.RenameItem(home.Document.Id, "Life"); vm.RefreshTrashedItems();
        Assert.Same(all, vm.TrashedItems); Assert.True(all.Filter(EditorDocumentKind.Note, "").Shows(listed)); Assert.Equal("Life", row.Place);
        vm.Notes.RenameItem(home.Document.Id, "Biology"); vm.RefreshTrashedItems();
        // Searched for, a subpage is found on its own.
        Assert.Equal("Biology / Cells", Assert.Single(all.Filter(EditorDocumentKind.Note, "membr")).Place);
        vm.PurgeTrashItemsPermanently(listed);
        Assert.Empty(vm.Notes.Trash);
    });

    [Fact] public void Two_archives_with_the_same_page_both_come_in() => Run((vm, folder) =>
    {
        var root = vm.Notes.AddNew(); root.Document.Title = "Shared"; vm.Notes.CreateSubpage(root.Document.Id);
        var path = Path.Combine(folder, "pages.zip"); var branch = vm.Notes.PageHierarchy().Branch(root.Document.Id);
        // Off this thread: waited for here, the export could never come back to it.
        Task.Run(() => NoteBranchArchive.ExportAsync(branch, path, folder, CancellationToken.None)).GetAwaiter().GetResult();
        foreach (var pages in new[] { path, path }.Select(p => NoteBranchArchive.Read(p, CancellationToken.None)).ToList()) vm.Notes.AddArchive(pages);
        Assert.Equal(6, vm.Notes.Items.Count); Assert.Equal(6, vm.Notes.Items.Select(n => n.Document.Id).Distinct().Count());
        Assert.Equal(3, vm.Notes.Items.Count(n => n.Document.Title == "Shared" && vm.Notes.PageHierarchy().Children(n.Document.Id).Count == 1));
    });

    [Fact] public void Favorites_keep_the_order_given_and_a_removal_is_undone_in_place() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var c = vm.Notes.AddNew();
        Assert.True(vm.Notes.SetFavorite(a.Document.Id, true));
        Assert.True(vm.Notes.SetFavorite(b.Document.Id, true, anchor: a.Document.Id, after: false));
        Assert.True(vm.Notes.SetFavorite(c.Document.Id, true));
        Assert.Equal([b.Document.Id, a.Document.Id, c.Document.Id], vm.Notes.FavoritePages().Select(p => p.Id));

        Assert.True(vm.Notes.SetFavorite(a.Document.Id, false));
        Assert.False(a.Document.IsPinned);
        Assert.Equal([b.Document.Id, c.Document.Id], vm.Notes.FavoritePages().Select(p => p.Id));

        Assert.True(vm.Notes.History.Undo());
        Assert.True(a.Document.IsPinned);
        Assert.Equal([b.Document.Id, a.Document.Id, c.Document.Id], vm.Notes.FavoritePages().Select(p => p.Id));
    });

    [Fact] public void Renames_and_icons_from_the_tree_are_undone() => Run((vm, _) =>
    {
        var page = vm.Notes.AddNew(); page.Document.Title = "Draft";
        Assert.False(vm.Notes.RenameItem(page.Document.Id, "   "));
        Assert.False(vm.Notes.RenameItem(page.Document.Id, "Draft"));
        Assert.True(vm.Notes.RenameItem(page.Document.Id, "  Final  "));
        Assert.Equal("Final", page.Document.Title);
        Assert.True(vm.Notes.SetPageIcon(page.Document.Id, "Lightbulb"));
        Assert.Equal("Lightbulb", page.Document.Icon);

        Assert.True(vm.Notes.History.Undo()); Assert.Null(page.Document.Icon);
        Assert.True(vm.Notes.History.Undo()); Assert.Equal("Draft", page.Document.Title);
        Assert.True(vm.Notes.History.Redo()); Assert.Equal("Final", page.Document.Title);
    });

    [Fact] public void Undo_keeps_the_last_fifty_steps_and_a_new_step_drops_what_could_be_redone() => Run((vm, _) =>
    {
        var page = vm.Notes.AddNew();
        for (var i = 0; i < 55; i++) Assert.True(vm.Notes.RenameItem(page.Document.Id, "Title " + i));
        var undone = 0; while (vm.Notes.History.Undo()) undone++;
        Assert.Equal(50, undone); Assert.Equal("Title 4", page.Document.Title);
        Assert.True(vm.Notes.History.Redo());
        Assert.True(vm.Notes.RenameItem(page.Document.Id, "Fresh"));
        Assert.False(vm.Notes.History.CanRedo);
    });

    [Fact] public void Taking_a_page_out_of_a_group_of_two_is_undone_with_the_group_and_its_name() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var under = vm.Notes.CreateSubpage(a.Document.Id); Settled(vm);
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); var group = Assert.Single(vm.Notes.Groups); var id = group.GroupId;
        Assert.True(vm.Notes.RenameGroup(group, "Biology"));
        vm.Notes.MoveToGroup([b], null);
        Assert.Null(b.Document.GroupId);
        Assert.True(vm.Notes.History.Undo());
        Assert.Equal([id, id, id], new[] { a, b, under }.Select(n => n.Document.GroupId!.Value)); Assert.Equal("Biology", Assert.Single(vm.Notes.Groups).Name);
        Assert.True(vm.Notes.History.Redo()); Assert.Null(b.Document.GroupId);
        Assert.True(vm.Notes.History.Undo());
        Assert.True(vm.Notes.History.Undo()); Assert.NotEqual("Biology", Assert.Single(vm.Notes.Groups).Name);
        Assert.True(vm.Notes.History.Undo()); Assert.Null(a.Document.GroupId); Assert.Null(under.Document.GroupId); Assert.Empty(vm.Notes.Groups);
    });

    [Fact] public void A_card_deleted_from_a_group_of_two_comes_back_to_it() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew();
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); Assert.True(vm.Notes.RenameGroup(vm.Notes.Groups[0], "Biology")); var id = vm.Notes.Groups[0].GroupId;
        vm.LibraryOf(EditorDocumentKind.Note).RequestDelete(a);
        Assert.DoesNotContain(a, vm.Notes.Items); Assert.Null(b.Document.GroupId); Assert.Empty(vm.Notes.Groups);
        Assert.True(vm.Notes.History.Undo());
        Assert.Contains(a, vm.Notes.Items); Assert.Equal(id, a.Document.GroupId); Assert.Equal(id, b.Document.GroupId); Assert.Equal("Biology", Assert.Single(vm.Notes.Groups).Name);
        Assert.True(vm.Notes.History.Redo()); Assert.DoesNotContain(a, vm.Notes.Items); Assert.Null(b.Document.GroupId);
    });

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Disbanding_a_group_is_undone(bool deletePages) => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew();
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); Assert.True(vm.Notes.RenameGroup(vm.Notes.Groups[0], "Biology")); var id = vm.Notes.Groups[0].GroupId;
        vm.Notes.DisbandGroup(vm.Notes.Groups[0], deletePages);
        Assert.Empty(vm.Notes.Groups); Assert.Equal(!deletePages, vm.Notes.Items.Contains(a));
        Assert.True(vm.Notes.History.Undo());
        Assert.Contains(a, vm.Notes.Items); Assert.Contains(b, vm.Notes.Items); Assert.Equal(id, a.Document.GroupId); Assert.Equal("Biology", Assert.Single(vm.Notes.Groups).Name);
    });

    [Fact] public void Cards_reordered_on_the_dashboard_go_back_with_the_sort_they_were_in() => Run((vm, _) =>
    {
        vm.Notes.SortKey = "title-asc";
        var pages = new[] { "A", "B", "C" }.Select(title => { var page = vm.Notes.AddNew(); Assert.True(vm.Notes.RenameItem(page.Document.Id, title)); return page; }).ToArray();
        string Shown() => string.Concat(vm.Notes.View.Cast<NoteCardViewModel>().Select(n => n.Document.Title));
        Assert.Equal("ABC", Shown());
        Assert.True(vm.TryReorderDashboard([pages[2]], pages[0], false)); Assert.Equal("CAB", Shown()); Assert.Equal("manual", vm.Notes.SortKey);
        Assert.True(vm.Notes.History.Undo()); Assert.Equal("ABC", Shown()); Assert.Equal("title-asc", vm.Notes.SortKey);
        Assert.True(vm.Notes.History.Redo()); Assert.Equal("CAB", Shown());
        // A sort chosen since is left alone by a step that did not change it.
        vm.Notes.SortKey = "title-desc"; DashboardGroups.Make(vm, DashboardMotionScope.Notes, pages[0].Document.Id, pages[1].Document.Id); vm.Notes.SortKey = "title-asc";
        Assert.True(vm.Notes.History.Undo()); Assert.Equal("title-asc", vm.Notes.SortKey); Assert.Equal("ABC", Shown());
    });

    [Fact] public void Notes_dropped_on_a_cards_middle_make_a_group_with_it_and_go_into_no_page() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var c = vm.Notes.AddNew(); var d = vm.Notes.AddNew(); var under = vm.Notes.CreateSubpage(a.Document.Id);
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); var group = a.Document.GroupId;
        var adapter = vm.CreateDashboardReorderAdapter(groups: false);
        void Before()
        {
            Assert.Equal(group, Assert.Single(vm.Notes.Groups).GroupId); Assert.Equal([a, b], vm.Notes.Groups[0].Items.ToHashSet());
            Assert.Null(c.Document.GroupId); Assert.Null(d.Document.GroupId); Assert.Equal(a.Document.Id, under.Document.ParentNoteId); Assert.Equal(group, under.Document.GroupId);
        }
        Before();
        // One of its own group has no middle, nor has a card for itself.
        Assert.False(adapter.CanGroup([a], b)); Assert.False(adapter.Group([a], b)); Assert.False(adapter.CanGroup([a], a));
        // Two on their own make a new group; nothing leaves the dashboard; one step takes it back.
        Assert.True(adapter.CanGroup([d], c)); Assert.True(adapter.Group([d], c));
        Assert.NotNull(c.Document.GroupId); Assert.Equal(c.Document.GroupId, d.Document.GroupId); Assert.Null(d.Document.ParentNoteId); Assert.Equal(2, vm.Notes.Groups.Count);
        Assert.True(vm.Notes.History.Undo()); Before();
        // Onto one in a group: into that group, several at once as well.
        Assert.True(adapter.Group([c, d], b)); Assert.Equal([a, b, c, d], Assert.Single(vm.Notes.Groups).Items.ToHashSet());
        Assert.True(vm.Notes.History.Undo()); Before();
        // Out of a group of two onto one on its own: nobody is left in a group alone, and its subpage comes along.
        Assert.True(adapter.Group([a], d)); Assert.Equal([a, d], Assert.Single(vm.Notes.Groups).Items.ToHashSet()); Assert.Null(b.Document.GroupId);
        Assert.Equal(a.Document.Id, under.Document.ParentNoteId); Assert.Equal(a.Document.GroupId, under.Document.GroupId);
        Assert.True(vm.Notes.History.Undo()); Before();
        // A subpage a search has found is not pulled out of its page by what is dropped on it.
        var inside = vm.Notes.CreateSubpage(c.Document.Id); Assert.False(adapter.CanGroup([d], inside)); Assert.False(adapter.Group([d], inside)); Assert.Equal(c.Document.Id, inside.Document.ParentNoteId);
        // With groups hidden the two would vanish; what is not in its library has no middle.
        vm.Notes.IsGroupsVisible = false; Assert.False(adapter.CanGroup([d], c));
        Assert.False(adapter.CanGroup([new QuizViewModel(new QuizDocument())], new QuizViewModel(new QuizDocument())));
    });

    [Fact] public void Chosen_pages_become_favourites_get_tags_and_export_with_their_subpages_from_either_view() => Run((vm, folder) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var under = vm.Notes.CreateSubpage(a.Document.Id); var deeper = vm.Notes.CreateSubpage(under.Document.Id);
        Assert.True(vm.Notes.SetFavorite(b.Document.Id, true)); var before = vm.Notes.FavoritePages().Select(p => p.Id).ToList();
        Assert.True(vm.Notes.SetFavorites([a.Document.Id, b.Document.Id, under.Document.Id], true));
        Assert.All(new[] { a, b, under }, p => Assert.True(p.Document.IsPinned)); Assert.Equal(b.Document.Id, vm.Notes.FavoritePages().First().Id);
        Assert.False(vm.Notes.SetFavorites([a.Document.Id], true));
        Assert.True(vm.Notes.History.Undo()); Assert.False(a.Document.IsPinned); Assert.False(under.Document.IsPinned); Assert.True(b.Document.IsPinned);
        ((ITreeSource)vm.Notes).SavePagePreferences(); Assert.Equal(before, vm.Notes.FavoritePages().Select(p => p.Id));

        Assert.Equal(2, vm.Notes.Tag([a.Document.Id, b.Document.Id], "biology, Cells; biology"));
        Assert.Equal(["biology", "Cells"], a.Document.Tags); Assert.Equal(0, vm.Notes.Tag([a.Document.Id], "BIOLOGY"));

        var path = Path.Combine(folder, "chosen.zip");
        // Its awaits come back to this thread: it keeps turning while the archive is written.
        var export = vm.Notes.ExportPagesAsync([under.Document.Id, a.Document.Id], path, CancellationToken.None);
        var frame = new DispatcherFrame(); export.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame); export.GetAwaiter().GetResult();
        Assert.Equal(new[] { a, under, deeper }.Select(p => p.Document.Id).Order(), NoteBranchArchive.Read(path, CancellationToken.None).Select(p => p.Id).Order());
        Assert.Equal(["MoveTo", "MassSelectPinSelected", "MassSelectUnpinSelected", "RenameSelected", "MassSelectAddTags", "SelectionExportSelected"],
            PageActionCatalog.SelectionMenu().SelectMany(g => g).Select(PageActionCatalog.HeaderKey));
    });

    [Fact] public void A_pages_icon_reaches_its_card_and_leaves_with_undo() => Run((vm, _) =>
    {
        var page = vm.Notes.AddNew(); var told = new List<string?>();
        page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.False(page.HasPageIcon);
        Assert.True(vm.Notes.SetPageIcon(page.Document.Id, nameof(Scriblucent.Icons.AppIconKind.Star)));
        Assert.Equal(Scriblucent.Icons.AppIconKind.Star, page.PageIcon); Assert.True(page.HasPageIcon); Assert.Contains(nameof(page.PageIcon), told);
        told.Clear(); Assert.True(vm.Notes.History.Undo());
        Assert.False(page.HasPageIcon); Assert.Contains(nameof(page.HasPageIcon), told);
    });

    [Fact] public void What_is_done_to_chosen_cards_is_one_step() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var c = vm.Notes.AddNew(); Settled(vm);
        vm.Ready(EditorDocumentKind.Note);
        var old = new DateTime(2026, 1, 1); foreach (var page in new[] { a, b, c }) page.Document.LastModified = old;
        void Choose() { vm.DashboardSelection.Begin(); vm.DashboardSelection.SelectAll(); Assert.Equal(3, vm.DashboardSelection.Count); }
        Choose(); vm.Notes.SetFavorites([a.Document.Id, b.Document.Id, c.Document.Id], true); Assert.All(vm.Notes.Items, n => Assert.True(n.Document.IsPinned));
        // A page edited since keeps its newer date.
        var edited = DateTime.Now.AddMinutes(5); b.Document.LastModified = edited;
        Assert.True(vm.Notes.History.Undo()); Assert.All(vm.Notes.Items, n => Assert.False(n.Document.IsPinned));
        Assert.Equal(old, a.Document.LastModified); Assert.Equal(edited, b.Document.LastModified);

        Choose(); vm.GroupSelectedNotesCommand.Execute(null); Assert.Single(vm.Notes.Groups); Assert.Equal(3, vm.Notes.Groups[0].Items.Count);
        Choose(); vm.RemoveSelectedFromGroupsCommand.Execute(null); Assert.Empty(vm.Notes.Groups);
        Assert.True(vm.Notes.History.Undo()); Assert.Equal(3, Assert.Single(vm.Notes.Groups).Items.Count);
        Assert.True(vm.Notes.History.Undo()); Assert.Empty(vm.Notes.Groups);

        Choose(); var names = vm.Notes.Items.Select(n => new RenameTarget(n.Document.Id, n.Document.Title)).ToArray();
        Assert.True(vm.Notes.Rename(names.Select((n, i) => new RenameChange(n.Id, n.Name, "Chapter " + i)).ToArray()));
        Assert.True(vm.Notes.History.Undo()); Assert.Equal(names.Select(n => n.Name).Order(), vm.Notes.Items.Select(n => n.Document.Title).Order());

        Choose(); vm.DeleteSelectedNotesCommand.Execute(null); Assert.Empty(vm.Notes.Items);
        Assert.True(vm.Notes.History.Undo()); Assert.Equal(3, vm.Notes.Items.Count);
        Assert.False(vm.Notes.History.CanUndo);
    });

    [Fact] public void A_favourite_back_from_the_trash_keeps_its_place() => Run((vm, _) =>
    {
        var pages = Enumerable.Range(0, 3).Select(_ => vm.Notes.AddNew()).ToArray();
        foreach (var page in pages) Assert.True(vm.Notes.SetFavorite(page.Document.Id, true));
        var order = vm.Notes.FavoritePages().Select(p => p.Id).ToArray();
        Assert.True(vm.Notes.TrashItems([order[0]])); ((ITreeSource)vm.Notes).SavePagePreferences();
        Assert.True(vm.Notes.History.Undo()); Assert.Equal(order, vm.Notes.FavoritePages().Select(p => p.Id));
    });

    [Fact] public void A_step_whose_pages_are_gone_is_dropped() => Run((vm, _) =>
    {
        var target = vm.Notes.AddNew(); var page = vm.Notes.AddNew(); Settled(vm);
        Assert.True(vm.Notes.MovePage(page.Document.Id, target.Document.Id));
        Assert.True(vm.Notes.TrashItems([target.Document.Id])); Assert.True(vm.Notes.EmptyTrash());
        // Each is dropped as it is come to.
        var steps = 0; for (; vm.Notes.History.CanUndo; steps++) Assert.False(vm.Notes.History.Undo());
        Assert.True(steps > 1);
    });

    [Fact] public void Duplicating_copies_the_branch_titles_the_copy_and_reports_damage_as_a_save_problem() => Run((vm, _) =>
    {
        var root = vm.Notes.AddNew(); root.Document.Title = "Biology";
        var child = vm.Notes.CreateSubpage(root.Document.Id); child.Document.Title = "Cells";
        var there = vm.Notes.Items.ToList(); Assert.True(vm.Notes.DuplicateItems([root.Document.Id, child.Document.Id]));
        var copy = Assert.Single(vm.Notes.Items.Except(there), page => page.Document.ParentNoteId is null).Document.Id;
        var copied = vm.Notes.Find(copy)!.Document;
        Assert.StartsWith("Biology", copied.Title); Assert.NotEqual("Biology", copied.Title);
        var copiedChild = Assert.Single(vm.Notes.Items, n => n.Document.ParentNoteId == copy);
        Assert.Equal("Cells", copiedChild.Document.Title);

        root.Document.ContentFormat = "unknown-format";
        Assert.Throws<IOException>(() => vm.Notes.DuplicateItems([root.Document.Id]));
    });

    [Fact] public void The_pages_panel_width_stays_within_its_limits() => Run((vm, _) =>
    {
        Assert.Equal(272, vm.PagesPanelWidth);
        vm.PagesPanelWidth = 900; Assert.Equal(420, vm.PagesPanelWidth);
        vm.PagesPanelWidth = 10; Assert.Equal(220, vm.PagesPanelWidth);
    });

    [Fact] public void A_new_page_and_a_copy_are_steps_of_their_own_and_undo_never_passes_over_them() => Run((vm, _) =>
    {
        var root = vm.Notes.AddNew(); var other = vm.Notes.AddNew(); Settled(vm);
        Assert.True(vm.Notes.MovePage(other.Document.Id, root.Document.Id));
        var child = vm.Notes.CreateSubpage(root.Document.Id);
        // Undo takes the new subpage back to the trash, not the move made before it.
        Assert.True(vm.Notes.History.Undo());
        Assert.Null(vm.Notes.Find(child.Document.Id)); Assert.Contains(vm.Notes.Trash, n => n.Document.Id == child.Document.Id);
        Assert.Equal(root.Document.Id, other.Document.ParentNoteId);
        Assert.True(vm.Notes.History.Redo()); Assert.NotNull(vm.Notes.Find(child.Document.Id));

        var there = vm.Notes.Items.ToList(); Assert.True(vm.Notes.DuplicateItems([root.Document.Id]));
        var copy = Assert.Single(vm.Notes.Items.Except(there), page => page.Document.ParentNoteId is null).Document.Id; var count = vm.Notes.Items.Count;
        Assert.True(vm.Notes.History.Undo());
        Assert.Null(vm.Notes.Find(copy)); Assert.Equal(count - 3, vm.Notes.Items.Count); // the copy, with its two subpages
        Assert.True(vm.Notes.History.Redo()); Assert.NotNull(vm.Notes.Find(copy)); Assert.Equal(count, vm.Notes.Items.Count);
        Assert.Equal(root.Document.Id, other.Document.ParentNoteId);
    });

    [Fact] public void Tags_added_to_chosen_pages_are_one_step() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); a.Document.Tags = ["biology"]; Settled(vm);
        Assert.Equal(2, vm.Notes.Tag([a.Document.Id, b.Document.Id], "Biology, exam"));
        Assert.Equal(["biology", "exam"], a.Document.Tags); Assert.Equal(["Biology", "exam"], b.Document.Tags);
        Assert.True(vm.Notes.History.Undo());
        Assert.Equal(["biology"], a.Document.Tags); Assert.Empty(b.Document.Tags);
        Assert.True(vm.Notes.History.Redo()); Assert.Equal(["Biology", "exam"], b.Document.Tags);
    });

    [Fact] public void Several_pages_carried_onto_Favorites_are_one_step() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var c = vm.Notes.AddNew(); Settled(vm);
        Assert.True(vm.Notes.SetFavorite(a.Document.Id, true));
        ((ITreeSource)vm.Notes).AsOneStep(() => { vm.Notes.SetFavorite(b.Document.Id, true, a.Document.Id, true); vm.Notes.SetFavorite(c.Document.Id, true, b.Document.Id, true); });
        Assert.Equal([a.Document.Id, b.Document.Id, c.Document.Id], vm.Notes.FavoritePages().Select(p => p.Id));
        Assert.True(vm.Notes.History.Undo());
        Assert.Equal([a.Document.Id], vm.Notes.FavoritePages().Select(p => p.Id));
        Assert.True(vm.Notes.History.Undo()); Assert.Empty(vm.Notes.FavoritePages()); Assert.False(vm.Notes.History.CanUndo);
        Assert.True(vm.Notes.History.Redo()); Assert.True(vm.Notes.History.Redo());
        Assert.Equal([a.Document.Id, b.Document.Id, c.Document.Id], vm.Notes.FavoritePages().Select(p => p.Id));
    });

    [Fact] public void A_favourite_change_that_changes_nothing_is_no_step() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); Settled(vm);
        Assert.True(vm.Notes.SetFavorite(a.Document.Id, false));
        Assert.False(vm.Notes.History.CanUndo);
        Assert.True(vm.Notes.SetFavorite(a.Document.Id, true)); Assert.True(vm.Notes.History.CanUndo);
        Assert.True(vm.Notes.History.Undo()); Assert.False(a.Document.IsPinned); Assert.False(vm.Notes.History.CanUndo);
    });

    [Fact] public void An_undo_that_could_not_be_saved_stays_to_be_tried_again() => Run((vm, _) =>
    {
        Settled(vm);
        var failing = true; var undone = 0;
        vm.Notes.History.Record(() => failing ? throw new IOException("disk") : ++undone > 0 ? Scriblucent.Library.UndoOutcome.Done : Scriblucent.Library.UndoOutcome.Gone, () => Scriblucent.Library.UndoOutcome.Done);
        Assert.Throws<IOException>(() => vm.Notes.History.Undo());
        Assert.True(vm.Notes.History.CanUndo);
        failing = false;
        Assert.True(vm.Notes.History.Undo()); Assert.Equal(1, undone); Assert.True(vm.Notes.History.CanRedo);
    });

    [Fact] public void A_page_made_from_a_group_header_is_in_that_group_and_undone_to_the_trash() => Run((vm, _) =>
    {
        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew();
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); var group = Assert.Single(vm.Notes.Groups).GroupId; Settled(vm);
        var page = vm.Notes.CreatePageInGroup(group);
        Assert.Equal(group, page.Document.GroupId); Assert.Null(page.Document.ParentNoteId);
        Assert.Contains(page, Assert.Single(vm.Notes.Groups).Items);
        Assert.True(vm.Notes.History.Undo()); Assert.Null(vm.Notes.Find(page.Document.Id));
        Assert.Null(vm.Notes.CreatePageInGroup(null).Document.GroupId);
        // A group gone meanwhile: the page is made ungrouped.
        Assert.Null(vm.Notes.CreatePageInGroup(Guid.NewGuid()).Document.GroupId);
    });
}
