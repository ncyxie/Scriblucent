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
    private static void Run(Action<MainViewModel, string> test)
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
                var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false }; cache.SetValue(null, settings);
                vm = new MainViewModel(settings, false, false) { PersistenceDirectoryOverride = Path.Combine(folder, "library") };
                test(vm, folder);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                vm?.FlushPendingNotesSaveBeforeExit(TimeSpan.FromSeconds(5)); AppSettingsService.Flush();
                AppSettingsService.SettingsDirectoryOverride = oldDirectory; cache.SetValue(null, previous);
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(40)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static List<PageTreeChangedEventArgs> Listen(MainViewModel vm)
    {
        var heard = new List<PageTreeChangedEventArgs>();
        vm.PageTreeChanged += (_, e) => heard.Add(e);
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
        vm.SelectedSortOptionKey = "title-asc";
        var page = vm.CreateNoteForEditor(); page.Document.Title = "Cells";
        vm.SaveNotes(); vm.FlushPendingNotesSaveBeforeExit(TimeSpan.FromSeconds(5));
        var heard = Listen(vm);

        // Text alone, sorted by title: nothing the tree shows.
        Assert.True(vm.CommitEditorNote(page, Edited(page, d => { d.Content = "<p>Mitosis</p>"; d.LastModified = DateTime.Now.AddMinutes(1); })));
        Assert.Empty(heard);

        // Its title: the tree hears of that page alone.
        Assert.True(vm.CommitEditorNote(page, Edited(page, d => d.Title = "Cell biology")));
        Assert.Single(heard); Assert.Equal([page.Document.Id], heard[0].Pages!);

        // Sorted by when pages changed, the same text edit moves the page among its siblings.
        vm.SelectedSortOptionKey = "last-modified-desc"; heard.Clear();
        Assert.True(vm.CommitEditorNote(page, Edited(page, d => { d.Content = "<p>Meiosis</p>"; d.LastModified = DateTime.Now.AddMinutes(2); })));
        Assert.Single(heard); Assert.Equal([page.Document.Id], heard[0].Pages!);
    });

    [Fact] public void A_dashboard_save_that_changes_nothing_the_tree_shows_raises_nothing() => Run((vm, _) =>
    {
        vm.SelectedSortOptionKey = "title-asc";
        var page = vm.CreateNoteForEditor(); vm.SaveNotes(); vm.FlushPendingNotesSaveBeforeExit(TimeSpan.FromSeconds(5));
        var heard = Listen(vm);
        page.Document.Content = "<p>Only text.</p>"; vm.SaveNotes(); vm.FlushPendingNotesSaveBeforeExit(TimeSpan.FromSeconds(5));
        Assert.Empty(heard);
        page.Document.ParentNoteId = null; page.Document.IsPinned = true; vm.SaveNotes(); vm.FlushPendingNotesSaveBeforeExit(TimeSpan.FromSeconds(5));
        Assert.Single(heard); Assert.Null(heard[0].Pages);
        var version = vm.PageTreeVersion;
        vm.SelectedSortOptionKey = "title-desc";
        Assert.True(vm.PageTreeVersion > version);
    });

    [Fact] public void The_editor_keeps_an_icon_set_from_the_tree() => Run((vm, _) =>
    {
        var page = vm.CreateNoteForEditor();
        var working = EditorHosting.Clone(page.Document);
        Assert.True(vm.SetPageIcon(page.Document.Id, "Star"));
        Assert.True(vm.CommitEditorNote(page, working));
        Assert.Equal("Star", page.Document.Icon);
    });

    [Fact] public void A_move_in_the_tree_is_undone_with_its_order_and_sort_and_redone() => Run((vm, _) =>
    {
        vm.SelectedSortOptionKey = "last-modified-desc";
        var first = vm.CreateNoteForEditor(); var second = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(first.Document.Id);
        Assert.True(vm.TreeMove(child.Document.Id, null, anchor: second.Document.Id, after: true));
        Assert.Null(child.Document.ParentNoteId); Assert.Equal("manual", vm.SelectedSortOptionKey);

        Assert.True(vm.UndoPageStep());
        Assert.Equal(first.Document.Id, child.Document.ParentNoteId); Assert.Equal("last-modified-desc", vm.SelectedSortOptionKey);
        Assert.False(vm.CanUndoPageStep); Assert.True(vm.CanRedoPageStep);

        Assert.True(vm.RedoPageStep());
        Assert.Null(child.Document.ParentNoteId); Assert.Equal("manual", vm.SelectedSortOptionKey);
        Assert.True(vm.CanUndoPageStep);
    });

    [Fact] public void Nesting_a_whole_selection_is_undone_as_one_step() => Run((vm, _) =>
    {
        var target = vm.CreateNoteForEditor(); var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var under = vm.CreateSubpage(a.Document.Id);
        Assert.True(vm.TreeMove(a.Document.Id, target.Document.Id, selection: new HashSet<Guid> { a.Document.Id, b.Document.Id, under.Document.Id }));
        Assert.Equal(target.Document.Id, a.Document.ParentNoteId); Assert.Equal(target.Document.Id, b.Document.ParentNoteId);
        Assert.Equal(a.Document.Id, under.Document.ParentNoteId);
        Assert.True(vm.UndoPageStep());
        Assert.Null(a.Document.ParentNoteId); Assert.Null(b.Document.ParentNoteId); Assert.Equal(a.Document.Id, under.Document.ParentNoteId);
    });

    [Fact] public void Pages_trashed_in_the_tree_come_back_with_their_subpages() => Run((vm, _) =>
    {
        var root = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(root.Document.Id); var other = vm.CreateNoteForEditor();
        Assert.Equal(2, vm.PageBranchCount([root.Document.Id]));
        Assert.True(vm.TreeTrash([root.Document.Id]));
        Assert.DoesNotContain(root, vm.Notes); Assert.DoesNotContain(child, vm.Notes); Assert.Contains(other, vm.Notes);
        Assert.True(vm.UndoPageStep());
        Assert.Contains(root, vm.Notes); Assert.Contains(child, vm.Notes); Assert.Equal(root.Document.Id, child.Document.ParentNoteId);
        Assert.True(vm.RedoPageStep());
        Assert.DoesNotContain(root, vm.Notes); Assert.DoesNotContain(child, vm.Notes);
    });

    [Fact] public void Favorites_keep_the_order_given_and_a_removal_is_undone_in_place() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var c = vm.CreateNoteForEditor();
        Assert.True(vm.SetFavorite(a.Document.Id, true));
        Assert.True(vm.SetFavorite(b.Document.Id, true, anchor: a.Document.Id, after: false));
        Assert.True(vm.SetFavorite(c.Document.Id, true));
        Assert.Equal([b.Document.Id, a.Document.Id, c.Document.Id], vm.FavoritePages().Select(p => p.Id));

        Assert.True(vm.TreeSetFavorite(a.Document.Id, false));
        Assert.False(a.Document.IsPinned);
        Assert.Equal([b.Document.Id, c.Document.Id], vm.FavoritePages().Select(p => p.Id));
        Assert.DoesNotContain(a.Document.Id, vm.FavoritePageOrder);

        Assert.True(vm.UndoPageStep());
        Assert.True(a.Document.IsPinned);
        Assert.Equal([b.Document.Id, a.Document.Id, c.Document.Id], vm.FavoritePages().Select(p => p.Id));
    });

    [Fact] public void Renames_and_icons_from_the_tree_are_undone() => Run((vm, _) =>
    {
        var page = vm.CreateNoteForEditor(); page.Document.Title = "Draft";
        Assert.False(vm.TreeRename(page.Document.Id, "   "));
        Assert.False(vm.TreeRename(page.Document.Id, "Draft"));
        Assert.True(vm.TreeRename(page.Document.Id, "  Final  "));
        Assert.Equal("Final", page.Document.Title);
        Assert.True(vm.TreeSetIcon(page.Document.Id, "Lightbulb"));
        Assert.Equal("Lightbulb", page.Document.Icon);

        Assert.True(vm.UndoPageStep()); Assert.Null(page.Document.Icon);
        Assert.True(vm.UndoPageStep()); Assert.Equal("Draft", page.Document.Title);
        Assert.True(vm.RedoPageStep()); Assert.Equal("Final", page.Document.Title);
    });

    [Fact] public void Undo_keeps_the_last_fifty_steps_and_a_new_step_drops_what_could_be_redone() => Run((vm, _) =>
    {
        var page = vm.CreateNoteForEditor();
        for (var i = 0; i < 55; i++) Assert.True(vm.TreeRename(page.Document.Id, "Title " + i));
        var undone = 0; while (vm.UndoPageStep()) undone++;
        Assert.Equal(50, undone); Assert.Equal("Title 4", page.Document.Title);
        Assert.True(vm.RedoPageStep());
        Assert.True(vm.TreeRename(page.Document.Id, "Fresh"));
        Assert.False(vm.CanRedoPageStep);
    });

    [Fact] public void A_step_whose_pages_are_gone_is_dropped() => Run((vm, _) =>
    {
        var target = vm.CreateNoteForEditor(); var page = vm.CreateNoteForEditor();
        Assert.True(vm.TreeMove(page.Document.Id, target.Document.Id));
        Assert.True(vm.TrashPageBranch(target.Document.Id));
        Assert.False(vm.UndoPageStep());
        Assert.False(vm.CanUndoPageStep);
    });

    [Fact] public void Duplicating_copies_the_branch_titles_the_copy_and_reports_damage_as_a_save_problem() => Run((vm, _) =>
    {
        var root = vm.CreateNoteForEditor(); root.Document.Title = "Biology";
        var child = vm.CreateSubpage(root.Document.Id); child.Document.Title = "Cells";
        var created = vm.DuplicatePages([root.Document.Id, child.Document.Id]);
        var copy = Assert.Single(created);
        var copied = vm.FindNoteById(copy)!.Document;
        Assert.StartsWith("Biology", copied.Title); Assert.NotEqual("Biology", copied.Title);
        var copiedChild = Assert.Single(vm.Notes, n => n.Document.ParentNoteId == copy);
        Assert.Equal("Cells", copiedChild.Document.Title);

        root.Document.ContentFormat = "unknown-format";
        Assert.Throws<IOException>(() => vm.DuplicatePages([root.Document.Id]));
    });

    [Fact] public void The_pages_panel_width_stays_within_its_limits() => Run((vm, _) =>
    {
        Assert.Equal(272, vm.PagesPanelWidth);
        vm.PagesPanelWidth = 900; Assert.Equal(420, vm.PagesPanelWidth);
        vm.PagesPanelWidth = 10; Assert.Equal(220, vm.PagesPanelWidth);
    });
}
