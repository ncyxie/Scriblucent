using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>Libraries are written on another thread: nothing kept may be missed, torn or lost by it.</summary>
[Collection("Layout reveal")]
public class LibrarySavingTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static void Pump(Func<bool> until)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!until())
        {
            Assert.True(DateTime.UtcNow < deadline, "It did not happen in time.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
            Dispatcher.PushFrame(frame); Thread.Sleep(2);
        }
    }

    private static string Notes(string folder) => Path.Combine(folder, "library", "notes.json");
    private static NoteDocument Stored(string folder, Guid id)
        => JsonSerializer.Deserialize<NotesStoreData>(File.ReadAllText(Notes(folder)))!.Notes.Single(note => note.Id == id);

    // ---- The writer alone ---------------------------------------------------------------------------

    /// <summary>A writer whose writes are these, each into a file nobody reads.</summary>
    private static LibraryWriter Writer(Func<Func<bool>> capture) => new(() =>
    {
        var write = capture();
        return new(Path.Combine(Path.GetTempPath(), "Scriblucent-writer-tests", Guid.NewGuid() + ".json"), stream => stream.WriteByte(1), () => { if (!write()) throw new IOException("As asked."); });
    });

    [Fact] public void What_is_asked_during_a_write_goes_with_one_more_of_the_latest_state() => PageActionsTests.Run((_, _) =>
    {
        using var hold = new ManualResetEventSlim();
        var state = 1; var writes = new List<int>(); var told = new List<string>();
        var writer = Writer(() => { var copy = state; return () => { if (copy == 1) hold.Wait(Limit); lock (writes) writes.Add(copy); return true; }; });
        writer.Save(saved => told.Add("first " + saved)); Assert.Empty(told);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        state = 2; writer.Save(saved => told.Add("second " + saved)); state = 3; writer.Save(saved => told.Add("third " + saved));
        Assert.True(writer.Busy); Assert.Empty(told);
        hold.Set(); Pump(() => !writer.Busy);
        Assert.Equal([1, 3], writes); Assert.Equal(["first True", "second True", "third True"], told);
    });

    [Fact] public void A_failed_write_is_over_only_when_no_other_waits_and_is_answered_last_first() => PageActionsTests.Run((_, _) =>
    {
        using var hold = new ManualResetEventSlim();
        bool[] results = [false, true, false]; var write = 0; var told = new List<string>();
        var writer = Writer(() => { var now = write++; return () => { hold.Wait(Limit); return results[now]; }; });
        writer.Save(saved => told.Add("a " + saved)); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        writer.Save(saved => told.Add("b " + saved)); hold.Set(); Assert.True(writer.Finish(Limit));
        Assert.Equal(["a True", "b True"], told);
        told.Clear(); writer.Save(saved => told.Add("c " + saved)); writer.Save(saved => told.Add("d " + saved)); Assert.True(writer.Finish(Limit));
        Assert.Equal(["d False", "c False"], told); Assert.Equal(3, write);
    });

    [Fact] public void Waiting_for_a_disk_that_does_not_answer_ends_and_the_answer_still_comes() => PageActionsTests.Run((_, _) =>
    {
        using var hold = new ManualResetEventSlim(); bool? told = null;
        var writer = Writer(() => () => { hold.Wait(Limit); return true; });
        writer.Save(saved => told = saved); Assert.False(writer.Finish(TimeSpan.FromMilliseconds(80))); Assert.Null(told); Assert.True(writer.Busy);
        hold.Set(); Pump(() => told is not null); Assert.True(told); Assert.False(writer.Busy);
    });

    [Fact] public void A_file_only_read_or_unchanged_is_left_alone() => PageActionsTests.Run((_, folder) =>
    {
        var path = Path.Combine(folder, "new", "file.json"); var content = "one"; var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        LibraryWriter New() => new(() => { var copy = System.Text.Encoding.UTF8.GetBytes(content); return new(path, stream => stream.Write(copy)); });
        void Save(LibraryWriter writer) { bool? saved = null; writer.Save(result => saved = result); Assert.True(writer.Finish(Limit)); Assert.True(saved); }
        var first = New(); Save(first); Assert.Equal("one", File.ReadAllText(path)); File.SetLastWriteTimeUtc(path, old); Save(first); Assert.Equal(old, File.GetLastWriteTimeUtc(path));
        // Another version of the app wrote it its own way: reading it is no reason to write it.
        File.WriteAllText(path, "ONE"); var second = New(); second.Loaded(); Save(second); Assert.Equal("ONE", File.ReadAllText(path));
        content = "two"; Save(second); Assert.Equal("two", File.ReadAllText(path));
        File.Delete(path); Save(second); Assert.Equal("two", File.ReadAllText(path));
    });

    [Fact] public void A_file_another_program_has_open_for_a_moment_is_still_written() => PageActionsTests.Run((_, folder) =>
    {
        var path = Path.Combine(folder, "busy.json"); File.WriteAllText(path, "old"); bool? saved = null;
        var writer = new LibraryWriter(() => new(path, stream => stream.Write("new"u8)));
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); using var done = new Timer(_ => reader.Dispose(), null, 150, Timeout.Infinite);
        writer.Save(result => saved = result); Assert.True(writer.Finish(Limit)); Assert.True(saved); Assert.Equal("new", File.ReadAllText(path));
    });

    // ---- Notes ----------------------------------------------------------------------------------------

    /// <summary>The check for "nothing changed" once listed fields by hand and had left some out: a title
    /// changed in the pages tree was said to be saved and was not.</summary>
    [Fact] public void Every_field_a_note_keeps_reaches_the_disk_when_it_alone_changes() => PageActionsTests.Run((vm, folder) =>
    {
        var note = vm.Notes.AddNew().Document; Assert.True(vm.Notes.TrySave());
        var kept = typeof(NoteDocument).GetProperties().Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition is null or JsonIgnoreCondition.WhenWritingNull);
        var tried = 0;
        foreach (var property in kept)
        {
            if (property.Name is nameof(NoteDocument.Id) or nameof(NoteDocument.ParentNoteId) or nameof(NoteDocument.GroupId)
                or nameof(NoteDocument.ScheduledAt) or nameof(NoteDocument.ScheduleNote)) continue; // Set right by the library itself.
            var before = File.ReadAllText(Notes(folder)); var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object? now = property.GetValue(note);
            object value = type == typeof(string) ? now + "x" : type == typeof(bool) ? now is not true : type == typeof(double) ? (double)(now ?? 0d) + 3 : type == typeof(DateTime) ? new DateTime(2031, 2, 3, 0, 0, 0, DateTimeKind.Utc)
                : type == typeof(List<string>) ? new List<string> { "tag" } : type.IsGenericType ? List(type) : Activator.CreateInstance(type)!;
            property.SetValue(note, value); Assert.True(vm.Notes.TrySave(), property.Name);
            Assert.True(before != File.ReadAllText(Notes(folder)), property.Name + " did not reach the disk."); tried++;
        }
        Assert.True(tried > 20, $"Only {tried} fields were tried.");
        static object List(Type type) { var list = (System.Collections.IList)Activator.CreateInstance(type)!; list.Add(Activator.CreateInstance(type.GetGenericArguments()[0])); return list; }
    });

    [Fact] public void A_title_and_an_icon_from_the_pages_tree_are_on_the_disk() => PageActionsTests.Run((vm, folder) =>
    {
        var page = vm.Notes.AddNew(); Assert.True(vm.Notes.TrySave());
        Assert.True(vm.Notes.RenameItem(page.Document.Id, "Cells")); Assert.True(vm.FinishSaving(Limit)); Assert.Equal("Cells", Stored(folder, page.Document.Id).Title);
        Assert.True(vm.Notes.SetPageIcon(page.Document.Id, "Star")); Assert.True(vm.FinishSaving(Limit)); Assert.Equal("Star", Stored(folder, page.Document.Id).Icon);
        Assert.True(vm.Notes.History.Undo()); Assert.True(vm.Notes.History.Undo()); Assert.True(vm.FinishSaving(Limit));
        Assert.Null(Stored(folder, page.Document.Id).Icon); Assert.NotEqual("Cells", Stored(folder, page.Document.Id).Title);
    });

    [Fact] public void Notes_changed_without_pause_never_spoil_a_write() => PageActionsTests.Run((vm, folder) =>
    {
        for (var i = 0; i < 300; i++) vm.Notes.AddNew();
        var note = vm.Notes.Items[150].Document; var turns = 0;
        for (var i = 0; i < 40; i++)
        {
            bool? saved = null; note.PreviewLayoutWidth = i; vm.Notes.Save(result => saved = result);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (until.ElapsedMilliseconds < 8) { note.Tags.Add("t"); note.Tags.RemoveAt(note.Tags.Count - 1); note.Schedules.Add(new()); note.Schedules.Clear(); turns++; }
            Assert.True(vm.FinishSaving(Limit)); Assert.True(saved);
        }
        Assert.True(turns > 1000); Assert.Equal(300, JsonSerializer.Deserialize<NotesStoreData>(File.ReadAllText(Notes(folder)))!.Notes.Count);
    });

    [Fact] public void Page_changes_that_cannot_be_saved_are_put_back_with_their_undo_steps_and_told_once() => PageActionsTests.Run((vm, folder) =>
    {
        var parent = vm.Notes.AddNew(); var page = vm.Notes.AddNew(); Assert.True(vm.Notes.RenameItem(page.Document.Id, "Before")); Assert.True(vm.Notes.TrySave());
        LibraryKit.ForgetSteps(vm.Notes.History); Assert.True(vm.Notes.RenameItem(page.Document.Id, "Kept")); Assert.True(vm.Notes.TrySave());
        var told = new List<string>(); vm.SaveFailed += (_, message) => told.Add(message);
        void Fails(Action act, Action check)
        {
            told.Clear(); act(); Assert.True(vm.FinishSaving(Limit)); check(); Pump(() => told.Count > 0); Assert.Single(told);
        }
        void AsBefore()
        {
            Assert.Equal("Kept", page.Document.Title); Assert.Null(page.Document.Icon); Assert.Null(page.Document.ParentNoteId);
            Assert.Contains(page, vm.Notes.Items); Assert.Empty(vm.Notes.Trash); Assert.True(vm.Notes.History.CanUndo); Assert.False(vm.Notes.History.CanRedo);
        }
        using (new FileStream(Notes(folder), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Fails(() => vm.Notes.RenameItem(page.Document.Id, "Lost"), AsBefore);
            Fails(() => vm.Notes.SetPageIcon(page.Document.Id, "Star"), AsBefore);
            Fails(() => vm.Notes.MovePage(page.Document.Id, parent.Document.Id), AsBefore);
            Fails(() => vm.Notes.TrashItems([page.Document.Id]), AsBefore);
            Fails(() => vm.Notes.Rename([new RenameChange(page.Document.Id, "Kept", "Lost")]), AsBefore);
            Fails(() => Assert.True(vm.Notes.History.Undo()), AsBefore);
            // Several at once, one on top of the other.
            Fails(() => { vm.Notes.RenameItem(page.Document.Id, "Once"); vm.Notes.RenameItem(page.Document.Id, "Twice"); vm.Notes.SetPageIcon(page.Document.Id, "Star"); vm.Notes.MovePage(page.Document.Id, parent.Document.Id); }, AsBefore);
        }
        Assert.True(vm.Notes.History.Undo()); Assert.Equal("Before", page.Document.Title);
        Assert.True(vm.Notes.TrySave()); Assert.Equal("Before", Stored(folder, page.Document.Id).Title);
    });

    [Fact] public void An_editors_note_that_cannot_be_saved_is_put_back_but_not_what_the_dashboard_changed_meanwhile() => PageActionsTests.Run((vm, folder) =>
    {
        var note = vm.Notes.AddNew(); note.Document.Content = "old"; Assert.True(vm.Notes.TrySave());
        var edited = EditorHosting.Clone(note.Document); edited.Content = "new"; edited.LastModified = edited.LastModified.AddMinutes(1); bool? saved = null;
        using (new FileStream(Notes(folder), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            vm.Notes.CommitFromEditor(edited, result => saved = result); Assert.Null(saved); Assert.Equal("new", note.Document.Content);
            note.Document.IsPinned = true; Assert.True(vm.FinishSaving(Limit));
        }
        Assert.False(saved); Assert.Equal("old", note.Document.Content); Assert.True(note.Document.IsPinned);
        vm.Notes.CommitFromEditor(edited, result => saved = result); Assert.True(vm.FinishSaving(Limit)); Assert.True(saved); Assert.Equal("new", note.Document.Content);
    });

    [Fact] public void A_refused_save_from_a_librarys_editor_takes_back_all_it_brought_but_not_the_dashboards_changes() => PageActionsTests.Run((vm, folder) =>
    {
        List<NoteScheduleEntry> On(string what) => [new() { ScheduledAt = new DateTime(2030, 1, 2, 9, 0, 0), Note = what }];
        var set = vm.FlashcardSets.AddOrUpdate(new FlashcardSetDocument { Title = "Old", Schedules = On("old") }); Assert.True(vm.FlashcardSets.FinishSaving(Limit));
        void Refused(Action meanwhile)
        {
            var edited = EditorHosting.Clone(set.Document); (edited.Title, edited.Schedules) = ("New", On("editor's")); bool? saved = null;
            using (new FileStream(Path.Combine(folder, "library", "flashcard-sets.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            { vm.FlashcardSets.CommitFromEditor(edited, result => saved = result); meanwhile(); Assert.True(vm.FlashcardSets.FinishSaving(Limit)); }
            Assert.False(saved); Assert.Equal("Old", set.Document.Title);
        }
        Refused(() => { }); Assert.Equal("old", Assert.Single(set.Document.Schedules).Note); Assert.False(set.Document.IsPinned);
        Refused(() => { set.Document.IsPinned = true; set.Document.Schedules = On("dashboard's"); });
        Assert.Equal("dashboard's", Assert.Single(set.Document.Schedules).Note); Assert.True(set.Document.IsPinned);
    });

    [Fact] public void A_library_that_could_not_be_read_is_not_written_over() => PageActionsTests.Run((vm, folder) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Notes(folder))!); File.WriteAllText(Notes(folder), "damaged");
        vm.LoadFailed(EditorDocumentKind.Note, true);
        Assert.False(vm.Notes.TrySave()); Assert.Equal("damaged", File.ReadAllText(Notes(folder)));
    });
}
