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
    private static void Settled(MainViewModel vm)
    {
        foreach (var name in new[] { "_pageUndo", "_pageRedo" })
            ((System.Collections.IList)typeof(MainViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!).Clear();
    }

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
        var first = vm.CreateNoteForEditor(); var second = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(first.Document.Id); Settled(vm);
        Assert.True(vm.MovePage(child.Document.Id, null, anchor: second.Document.Id, after: true));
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
        Assert.True(vm.MovePage(a.Document.Id, target.Document.Id, selection: new HashSet<Guid> { a.Document.Id, b.Document.Id, under.Document.Id }));
        Assert.Equal(target.Document.Id, a.Document.ParentNoteId); Assert.Equal(target.Document.Id, b.Document.ParentNoteId);
        Assert.Equal(a.Document.Id, under.Document.ParentNoteId);
        Assert.True(vm.UndoPageStep());
        Assert.Null(a.Document.ParentNoteId); Assert.Null(b.Document.ParentNoteId); Assert.Equal(a.Document.Id, under.Document.ParentNoteId);
    });

    [Fact] public void Pages_trashed_in_the_tree_come_back_with_their_subpages() => Run((vm, _) =>
    {
        var root = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(root.Document.Id); var other = vm.CreateNoteForEditor();
        Assert.Equal(2, vm.PageBranchCount([root.Document.Id]));
        Assert.True(vm.TrashPages([root.Document.Id]));
        Assert.DoesNotContain(root, vm.Notes); Assert.DoesNotContain(child, vm.Notes); Assert.Contains(other, vm.Notes);
        Assert.True(vm.UndoPageStep());
        Assert.Contains(root, vm.Notes); Assert.Contains(child, vm.Notes); Assert.Equal(root.Document.Id, child.Document.ParentNoteId);
        Assert.True(vm.RedoPageStep());
        Assert.DoesNotContain(root, vm.Notes); Assert.DoesNotContain(child, vm.Notes);
    });

    private static TrashItemViewModel Trashed(MainViewModel vm, NoteCardViewModel page) => vm.TrashedItems.First(i => i.Id == page.Document.Id);

    [Fact] public void Several_pages_restored_from_the_trash_come_with_their_subpages_and_parents() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var underA = vm.CreateSubpage(a.Document.Id);
        var b = vm.CreateNoteForEditor(); var underB = vm.CreateSubpage(b.Document.Id);
        Assert.True(vm.TrashPages([a.Document.Id, b.Document.Id]));
        // One by its top page, the other by its subpage.
        vm.RestoreTrashItems([Trashed(vm, a), Trashed(vm, underB)]);
        Assert.Empty(vm.TrashedNotes);
        Assert.Equal(a.Document.Id, underA.Document.ParentNoteId); Assert.Equal(b.Document.Id, underB.Document.ParentNoteId);
        Assert.All(new[] { a, underA, b, underB }, page => { Assert.Contains(page, vm.Notes); Assert.False(page.Document.IsDeleted); });
    });

    [Fact] public void A_restore_is_undone_into_the_trash_as_it_was_and_redone() => Run((vm, _) =>
    {
        var root = vm.CreateNoteForEditor(); var child = vm.CreateSubpage(root.Document.Id); vm.CreateNoteForEditor();
        Assert.True(vm.TrashPages([root.Document.Id]));
        var deleted = DateTime.UtcNow.AddDays(-12); root.Document.DeletedAt = deleted;
        vm.RestoreTrashItem(Trashed(vm, root));
        Assert.Contains(child, vm.Notes);
        Assert.True(vm.UndoPageStep());
        Assert.Equal(2, vm.TrashedNotes.Count); Assert.Equal(deleted, root.Document.DeletedAt); Assert.True(root.Document.IsDeleted);
        Assert.True(vm.RedoPageStep());
        Assert.Empty(vm.TrashedNotes); Assert.Equal(root.Document.Id, child.Document.ParentNoteId);
        // And back past it: the restore, then the delete before it.
        Assert.True(vm.UndoPageStep()); Assert.True(vm.UndoPageStep());
        Assert.Contains(root, vm.Notes); Assert.Contains(child, vm.Notes);
    });

    [Fact] public void The_trash_lists_a_page_with_its_subpages_and_where_it_was() => Run((vm, _) =>
    {
        var home = vm.CreateNoteForEditor(); home.Document.Title = "Biology";
        var cells = vm.CreateSubpage(home.Document.Id); cells.Document.Title = "Cells";
        var membranes = vm.CreateSubpage(cells.Document.Id); membranes.Document.Title = "Membranes";
        var other = vm.CreateNoteForEditor(); other.Document.Title = "Other";
        Assert.True(vm.TrashPages([cells.Document.Id, other.Document.Id]));
        var all = (LazyTrashItemList)vm.TrashedItems;
        var listed = all.Filter(TrashItemKind.Note, "");
        Assert.Equal(new[] { "Cells", "Other" }, listed.Select(i => i.Title).Order());
        Assert.Equal(listed.Count, all.Filter(null, "").Count);
        var row = listed.First(i => i.Title == "Cells");
        Assert.Equal("Biology", row.Place); Assert.Equal(1, row.Subpages); Assert.True(row.HasSubpages);
        Assert.Equal(("", 0), listed.First(i => i.Title == "Other") is var top ? (top.Place, top.Subpages) : default);
        // Searched for, a subpage is found on its own.
        Assert.Equal("Biology / Cells", Assert.Single(all.Filter(TrashItemKind.Note, "membr")).Place);
        vm.PurgeTrashItemsPermanently(listed);
        Assert.Empty(vm.TrashedNotes);
    });

    [Fact] public void Two_archives_with_the_same_page_both_come_in() => Run((vm, folder) =>
    {
        var root = vm.CreateNoteForEditor(); root.Document.Title = "Shared"; vm.CreateSubpage(root.Document.Id);
        var path = Path.Combine(folder, "pages.zip"); var branch = vm.PageHierarchy().Branch(root.Document.Id);
        // Off this thread: waited for here, the export could never come back to it.
        Task.Run(() => NoteBranchArchive.ExportAsync(branch, path, folder, CancellationToken.None)).GetAwaiter().GetResult();
        foreach (var pages in new[] { path, path }.Select(p => NoteBranchArchive.Read(p, CancellationToken.None)).ToList()) vm.AddPageArchive(pages);
        Assert.Equal(6, vm.Notes.Count); Assert.Equal(6, vm.Notes.Select(n => n.Document.Id).Distinct().Count());
        Assert.Equal(3, vm.Notes.Count(n => n.Document.Title == "Shared" && vm.PageHierarchy().Children(n.Document.Id).Count == 1));
    });

    [Fact] public void Favorites_keep_the_order_given_and_a_removal_is_undone_in_place() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var c = vm.CreateNoteForEditor();
        Assert.True(vm.SetFavorite(a.Document.Id, true));
        Assert.True(vm.SetFavorite(b.Document.Id, true, anchor: a.Document.Id, after: false));
        Assert.True(vm.SetFavorite(c.Document.Id, true));
        Assert.Equal([b.Document.Id, a.Document.Id, c.Document.Id], vm.FavoritePages().Select(p => p.Id));

        Assert.True(vm.SetFavorite(a.Document.Id, false));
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
        Assert.False(vm.RenamePage(page.Document.Id, "   "));
        Assert.False(vm.RenamePage(page.Document.Id, "Draft"));
        Assert.True(vm.RenamePage(page.Document.Id, "  Final  "));
        Assert.Equal("Final", page.Document.Title);
        Assert.True(vm.SetPageIcon(page.Document.Id, "Lightbulb"));
        Assert.Equal("Lightbulb", page.Document.Icon);

        Assert.True(vm.UndoPageStep()); Assert.Null(page.Document.Icon);
        Assert.True(vm.UndoPageStep()); Assert.Equal("Draft", page.Document.Title);
        Assert.True(vm.RedoPageStep()); Assert.Equal("Final", page.Document.Title);
    });

    [Fact] public void Undo_keeps_the_last_fifty_steps_and_a_new_step_drops_what_could_be_redone() => Run((vm, _) =>
    {
        var page = vm.CreateNoteForEditor();
        for (var i = 0; i < 55; i++) Assert.True(vm.RenamePage(page.Document.Id, "Title " + i));
        var undone = 0; while (vm.UndoPageStep()) undone++;
        Assert.Equal(50, undone); Assert.Equal("Title 4", page.Document.Title);
        Assert.True(vm.RedoPageStep());
        Assert.True(vm.RenamePage(page.Document.Id, "Fresh"));
        Assert.False(vm.CanRedoPageStep);
    });

    [Fact] public void Taking_a_page_out_of_a_group_of_two_is_undone_with_the_group_and_its_name() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var under = vm.CreateSubpage(a.Document.Id); Settled(vm);
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); var group = Assert.Single(vm.NoteGroups); var id = group.GroupId;
        Assert.True(vm.RenameGroup(group, "Biology"));
        vm.RemoveFromGroup(b);
        Assert.Null(b.Document.GroupId);
        Assert.True(vm.UndoPageStep());
        Assert.Equal([id, id, id], new[] { a, b, under }.Select(n => n.Document.GroupId!.Value)); Assert.Equal("Biology", Assert.Single(vm.NoteGroups).Name);
        Assert.True(vm.RedoPageStep()); Assert.Null(b.Document.GroupId);
        Assert.True(vm.UndoPageStep());
        Assert.True(vm.UndoPageStep()); Assert.Null(a.Document.GroupId); Assert.Null(under.Document.GroupId); Assert.Empty(vm.NoteGroups);
        Assert.False(vm.CanUndoPageStep);
    });

    [Fact] public void A_card_deleted_from_a_group_of_two_comes_back_to_it() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor();
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); Assert.True(vm.RenameGroup(vm.NoteGroups[0], "Biology")); var id = vm.NoteGroups[0].GroupId;
        a.DeleteCommand.Execute(null);
        Assert.DoesNotContain(a, vm.Notes); Assert.Null(b.Document.GroupId); Assert.Empty(vm.NoteGroups);
        Assert.True(vm.UndoPageStep());
        Assert.Contains(a, vm.Notes); Assert.Equal(id, a.Document.GroupId); Assert.Equal(id, b.Document.GroupId); Assert.Equal("Biology", Assert.Single(vm.NoteGroups).Name);
        Assert.True(vm.RedoPageStep()); Assert.DoesNotContain(a, vm.Notes); Assert.Null(b.Document.GroupId);
    });

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Disbanding_a_group_is_undone(bool deletePages) => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor();
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); Assert.True(vm.RenameGroup(vm.NoteGroups[0], "Biology")); var id = vm.NoteGroups[0].GroupId;
        vm.DisbandGroup(vm.NoteGroups[0], deletePages);
        Assert.Empty(vm.NoteGroups); Assert.Equal(!deletePages, vm.Notes.Contains(a));
        Assert.True(vm.UndoPageStep());
        Assert.Contains(a, vm.Notes); Assert.Contains(b, vm.Notes); Assert.Equal(id, a.Document.GroupId); Assert.Equal("Biology", Assert.Single(vm.NoteGroups).Name);
    });

    [Fact] public void Cards_reordered_on_the_dashboard_go_back_with_the_sort_they_were_in() => Run((vm, _) =>
    {
        vm.SelectedSortOptionKey = "title-asc";
        var pages = new[] { "A", "B", "C" }.Select(title => { var page = vm.CreateNoteForEditor(); Assert.True(vm.RenamePage(page.Document.Id, title)); return page; }).ToArray();
        string Shown() => string.Concat(vm.NotesView.Cast<NoteCardViewModel>().Select(n => n.Document.Title));
        Assert.Equal("ABC", Shown());
        Assert.True(vm.TryReorderDashboard([pages[2]], pages[0], false)); Assert.Equal("CAB", Shown()); Assert.Equal("manual", vm.SelectedSortOptionKey);
        Assert.True(vm.UndoPageStep()); Assert.Equal("ABC", Shown()); Assert.Equal("title-asc", vm.SelectedSortOptionKey);
        Assert.True(vm.RedoPageStep()); Assert.Equal("CAB", Shown());
        // A sort chosen since is left alone by a step that did not change it.
        vm.SelectedSortOptionKey = "title-desc"; DashboardGroups.Make(vm, DashboardMotionScope.Notes, pages[0].Document.Id, pages[1].Document.Id); vm.SelectedSortOptionKey = "title-asc";
        Assert.True(vm.UndoPageStep()); Assert.Equal("title-asc", vm.SelectedSortOptionKey); Assert.Equal("ABC", Shown());
    });

    [Fact] public void Cards_dropped_on_a_cards_middle_become_its_subpages_and_leave_no_group_of_one() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var target = vm.CreateNoteForEditor(); var under = vm.CreateSubpage(a.Document.Id);
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); var group = a.Document.GroupId;
        var adapter = vm.CreateDashboardReorderAdapter(groups: false);
        Assert.True(adapter.CanNest([a], target)); Assert.False(adapter.CanNest([a], under)); Assert.False(adapter.CanNest([a], a));
        Assert.False(adapter.Nest([a], under)); Assert.Null(a.Document.ParentNoteId);
        Assert.True(adapter.Nest([a], target));
        Assert.Equal(target.Document.Id, a.Document.ParentNoteId); Assert.Null(a.Document.GroupId); Assert.Null(under.Document.GroupId);
        Assert.Null(b.Document.GroupId); Assert.Empty(vm.NoteGroups); Assert.Contains(target.Document.Id, vm.ExpandedNotePages);
        Assert.Equal([b, target], vm.NotesView.Cast<NoteCardViewModel>().ToHashSet());
        Assert.True(vm.UndoPageStep()); Assert.Null(a.Document.ParentNoteId); Assert.Equal(group, a.Document.GroupId); Assert.Equal(group, b.Document.GroupId); Assert.Equal(2, Assert.Single(vm.NoteGroups).Notes.Count);
        // While choosing, the chosen cards go in together, as in the tree, and the choice ends with them gone.
        vm.DashboardSelection.Begin(a.Document.Id); vm.DashboardSelection.Toggle(b.Document.Id);
        Assert.True(adapter.CanNest([a, b], target)); Assert.True(adapter.Nest([a, b], target));
        Assert.Equal(target.Document.Id, a.Document.ParentNoteId); Assert.Equal(target.Document.Id, b.Document.ParentNoteId);
        Assert.False(vm.DashboardSelection.IsActive); Assert.Equal([target], vm.NotesView.Cast<NoteCardViewModel>().ToHashSet());
        Assert.True(vm.UndoPageStep()); Assert.Null(a.Document.ParentNoteId); Assert.Null(b.Document.ParentNoteId);
        // The other dashboards' cards have no middle.
        Assert.Null(adapter.CanNest([new QuizViewModel(new QuizDocument())], new QuizViewModel(new QuizDocument())));
    });

    [Fact] public void Chosen_pages_become_favourites_get_tags_and_export_with_their_subpages_from_either_view() => Run((vm, folder) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var under = vm.CreateSubpage(a.Document.Id); var deeper = vm.CreateSubpage(under.Document.Id);
        Assert.True(vm.SetFavorite(b.Document.Id, true)); var before = vm.FavoritePageOrder.ToList();
        Assert.True(vm.SetFavorites([a.Document.Id, b.Document.Id, under.Document.Id], true));
        Assert.All(new[] { a, b, under }, p => Assert.True(p.Document.IsPinned)); Assert.Equal(b.Document.Id, vm.FavoritePages().First().Id);
        Assert.False(vm.SetFavorites([a.Document.Id], true));
        Assert.True(vm.UndoPageStep()); Assert.False(a.Document.IsPinned); Assert.False(under.Document.IsPinned); Assert.True(b.Document.IsPinned);
        vm.SavePagePreferences(); Assert.Equal(before, vm.FavoritePageOrder);

        Assert.Equal(2, vm.AddTagsToPages([a.Document.Id, b.Document.Id], "biology, Cells; biology"));
        Assert.Equal(["biology", "Cells"], a.Document.Tags); Assert.Equal(0, vm.AddTagsToPages([a.Document.Id], "BIOLOGY"));

        var path = Path.Combine(folder, "chosen.zip");
        // Its awaits come back to this thread: it keeps turning while the archive is written.
        var export = vm.ExportPagesAsync([under.Document.Id, a.Document.Id], path, CancellationToken.None);
        var frame = new DispatcherFrame(); export.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame); export.GetAwaiter().GetResult();
        Assert.Equal(new[] { a, under, deeper }.Select(p => p.Document.Id).Order(), NoteBranchArchive.Read(path, CancellationToken.None).Select(p => p.Id).Order());
        Assert.Equal(["MoveTo", "MassSelectPinSelected", "MassSelectUnpinSelected", "RenameSelected", "MassSelectAddTags", "SelectionExportSelected"],
            PageActionCatalog.SelectionMenu().SelectMany(g => g).Select(PageActionCatalog.HeaderKey));
    });

    [Fact] public void A_pages_icon_reaches_its_card_and_its_scroll_tile() => Run((vm, _) =>
    {
        var page = vm.CreateNoteForEditor(); var told = new List<string?>();
        page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.False(page.HasPageIcon); var plain = Scriblucent.Rendering.SkiaTileRenderers.Notes.BuildSignature(page);
        using var plainTile = Scriblucent.Rendering.SkiaTileRenderers.Notes.Render(page, 1, 0, out double _);
        // Columns of the title row with ink: the icon adds its own before the title.
        static int Lead(SkiaSharp.SKBitmap tile)
        {
            var top = (int)(Scriblucent.Rendering.SkiaCardRenderer.CardMarginDip + Scriblucent.Rendering.SkiaCardRenderer.CardPaddingDip);
            var face = tile.GetPixel(tile.Width / 2, top + 70); var columns = 0;
            for (var x = top; x < tile.Width - top - 40; x++)
                if (Enumerable.Range(top - 2, 22).Any(y => { var p = tile.GetPixel(x, y); return Math.Abs(p.Red - face.Red) + Math.Abs(p.Green - face.Green) + Math.Abs(p.Blue - face.Blue) > 90; })) columns++;
            return columns;
        }
        Assert.True(vm.SetPageIcon(page.Document.Id, nameof(Scriblucent.Icons.AppIconKind.Star)));
        Assert.Equal(Scriblucent.Icons.AppIconKind.Star, page.PageIcon); Assert.True(page.HasPageIcon); Assert.Contains(nameof(page.PageIcon), told);
        Assert.NotEqual(plain, Scriblucent.Rendering.SkiaTileRenderers.Notes.BuildSignature(page));
        Assert.NotNull(Scriblucent.Rendering.SkiaCardRenderer.PageIconData("Star"));
        // The tile draws the icon first in the title row, and the title after it.
        using (var tile = Scriblucent.Rendering.SkiaTileRenderers.Notes.Render(page, 1, 0, out double _)) Assert.True(Lead(tile) > Lead(plainTile) + 10, $"ink {Lead(tile)} vs {Lead(plainTile)} columns");
        told.Clear(); Assert.True(vm.UndoPageStep());
        Assert.False(page.HasPageIcon); Assert.Contains(nameof(page.HasPageIcon), told);
        Assert.Equal(plain, Scriblucent.Rendering.SkiaTileRenderers.Notes.BuildSignature(page));
    });

    [Fact] public void What_is_done_to_chosen_cards_is_one_step() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var c = vm.CreateNoteForEditor(); Settled(vm);
        typeof(MainViewModel).GetField("_isNotesDashboardReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(vm, true);
        var old = new DateTime(2026, 1, 1); foreach (var page in new[] { a, b, c }) page.Document.LastModified = old;
        void Choose() { vm.DashboardSelection.Begin(); vm.DashboardSelection.SelectAll(); Assert.Equal(3, vm.DashboardSelection.Count); }
        Choose(); vm.PinSelectedNotesCommand.Execute(null); Assert.All(vm.Notes, n => Assert.True(n.Document.IsPinned));
        // A page edited since keeps its newer date.
        var edited = DateTime.Now.AddMinutes(5); b.Document.LastModified = edited;
        Assert.True(vm.UndoPageStep()); Assert.All(vm.Notes, n => Assert.False(n.Document.IsPinned));
        Assert.Equal(old, a.Document.LastModified); Assert.Equal(edited, b.Document.LastModified);

        Choose(); vm.GroupSelectedNotesCommand.Execute(null); Assert.Single(vm.NoteGroups); Assert.Equal(3, vm.NoteGroups[0].Notes.Count);
        Choose(); vm.RemoveSelectedFromGroupsCommand.Execute(null); Assert.Empty(vm.NoteGroups);
        Assert.True(vm.UndoPageStep()); Assert.Equal(3, Assert.Single(vm.NoteGroups).Notes.Count);
        Assert.True(vm.UndoPageStep()); Assert.Empty(vm.NoteGroups);

        Choose(); var names = vm.SelectedDashboardRenameTargets();
        Assert.True(vm.TryRenameDashboardSelection(names.Select((n, i) => new RenameChange(n.Id, n.Name, "Chapter " + i)).ToArray()));
        Assert.True(vm.UndoPageStep()); Assert.Equal(names.Select(n => n.Name).Order(), vm.Notes.Select(n => n.Document.Title).Order());

        Choose(); vm.DeleteSelectedNotesCommand.Execute(null); Assert.Empty(vm.Notes);
        Assert.True(vm.UndoPageStep()); Assert.Equal(3, vm.Notes.Count);
        Assert.False(vm.CanUndoPageStep);
    });

    [Fact] public void A_favourite_back_from_the_trash_keeps_its_place() => Run((vm, _) =>
    {
        var pages = Enumerable.Range(0, 3).Select(_ => vm.CreateNoteForEditor()).ToArray();
        foreach (var page in pages) Assert.True(vm.SetFavorite(page.Document.Id, true));
        var order = vm.FavoritePages().Select(p => p.Id).ToArray();
        Assert.True(vm.TrashPages([order[0]])); vm.SavePagePreferences();
        Assert.True(vm.UndoPageStep()); Assert.Equal(order, vm.FavoritePages().Select(p => p.Id));
    });

    [Fact] public void A_step_whose_pages_are_gone_is_dropped() => Run((vm, _) =>
    {
        var target = vm.CreateNoteForEditor(); var page = vm.CreateNoteForEditor(); Settled(vm);
        Assert.True(vm.MovePage(page.Document.Id, target.Document.Id));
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

    [Fact] public void A_new_page_and_a_copy_are_steps_of_their_own_and_undo_never_passes_over_them() => Run((vm, _) =>
    {
        var root = vm.CreateNoteForEditor(); var other = vm.CreateNoteForEditor(); Settled(vm);
        Assert.True(vm.MovePage(other.Document.Id, root.Document.Id));
        var child = vm.CreateSubpage(root.Document.Id);
        // Undo takes the new subpage back to the trash, not the move made before it.
        Assert.True(vm.UndoPageStep());
        Assert.Null(vm.FindNoteById(child.Document.Id)); Assert.Contains(vm.TrashedNotes, n => n.Document.Id == child.Document.Id);
        Assert.Equal(root.Document.Id, other.Document.ParentNoteId);
        Assert.True(vm.RedoPageStep()); Assert.NotNull(vm.FindNoteById(child.Document.Id));

        var copies = vm.DuplicatePages([root.Document.Id]);
        var copy = Assert.Single(copies); var count = vm.Notes.Count;
        Assert.True(vm.UndoPageStep());
        Assert.Null(vm.FindNoteById(copy)); Assert.Equal(count - 3, vm.Notes.Count); // the copy, with its two subpages
        Assert.True(vm.RedoPageStep()); Assert.NotNull(vm.FindNoteById(copy)); Assert.Equal(count, vm.Notes.Count);
        Assert.Equal(root.Document.Id, other.Document.ParentNoteId);
    });

    [Fact] public void Tags_added_to_chosen_pages_are_one_step() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); a.Document.Tags = ["biology"]; Settled(vm);
        Assert.Equal(2, vm.AddTagsToPages([a.Document.Id, b.Document.Id], "Biology, exam"));
        Assert.Equal(["biology", "exam"], a.Document.Tags); Assert.Equal(["Biology", "exam"], b.Document.Tags);
        Assert.True(vm.UndoPageStep());
        Assert.Equal(["biology"], a.Document.Tags); Assert.Empty(b.Document.Tags);
        Assert.True(vm.RedoPageStep()); Assert.Equal(["Biology", "exam"], b.Document.Tags);
    });

    [Fact] public void Several_pages_carried_onto_Favorites_are_one_step() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var c = vm.CreateNoteForEditor(); Settled(vm);
        Assert.True(vm.SetFavorite(a.Document.Id, true));
        vm.AsOnePageStep(() => { vm.SetFavorite(b.Document.Id, true, a.Document.Id, true); vm.SetFavorite(c.Document.Id, true, b.Document.Id, true); });
        Assert.Equal([a.Document.Id, b.Document.Id, c.Document.Id], vm.FavoritePages().Select(p => p.Id));
        Assert.True(vm.UndoPageStep());
        Assert.Equal([a.Document.Id], vm.FavoritePages().Select(p => p.Id));
        Assert.True(vm.UndoPageStep()); Assert.Empty(vm.FavoritePages()); Assert.False(vm.CanUndoPageStep);
        Assert.True(vm.RedoPageStep()); Assert.True(vm.RedoPageStep());
        Assert.Equal([a.Document.Id, b.Document.Id, c.Document.Id], vm.FavoritePages().Select(p => p.Id));
    });

    [Fact] public void A_favourite_change_that_changes_nothing_is_no_step() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); Settled(vm);
        Assert.True(vm.SetFavorite(a.Document.Id, false));
        Assert.False(vm.CanUndoPageStep);
        Assert.True(vm.SetFavorite(a.Document.Id, true)); Assert.True(vm.CanUndoPageStep);
        Assert.True(vm.UndoPageStep()); Assert.False(a.Document.IsPinned); Assert.False(vm.CanUndoPageStep);
    });

    [Fact] public void An_undo_that_could_not_be_saved_stays_to_be_tried_again() => Run((vm, _) =>
    {
        Settled(vm);
        var failing = true; var undone = 0;
        var step = typeof(MainViewModel).GetNestedType("PageStep", BindingFlags.NonPublic)!;
        var made = Activator.CreateInstance(step, new Func<bool>(() => failing ? throw new IOException("disk") : ++undone > 0), new Func<bool>(() => true))!;
        ((System.Collections.IList)typeof(MainViewModel).GetField("_pageUndo", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!).Add(made);
        Assert.Throws<IOException>(() => vm.UndoPageStep());
        Assert.True(vm.CanUndoPageStep);
        failing = false;
        Assert.True(vm.UndoPageStep()); Assert.Equal(1, undone); Assert.True(vm.CanRedoPageStep);
    });

    [Fact] public void A_page_made_from_a_group_header_is_in_that_group_and_undone_to_the_trash() => Run((vm, _) =>
    {
        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor();
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id); var group = Assert.Single(vm.NoteGroups).GroupId; Settled(vm);
        var page = vm.CreatePageInGroup(group);
        Assert.Equal(group, page.Document.GroupId); Assert.Null(page.Document.ParentNoteId);
        Assert.Contains(page, Assert.Single(vm.NoteGroups).Notes);
        Assert.True(vm.UndoPageStep()); Assert.Null(vm.FindNoteById(page.Document.Id));
        Assert.Null(vm.CreatePageInGroup(null).Document.GroupId);
        // A group gone meanwhile: the page is made ungrouped.
        Assert.Null(vm.CreatePageInGroup(Guid.NewGuid()).Document.GroupId);
    });
}
