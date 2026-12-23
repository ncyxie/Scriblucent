using System.Text.Json;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests.LibraryRecords;

/// <summary>
/// The flashcards, quizzes and mind maps libraries do today what they did when these records were
/// made (TestData/Library): the same steps for each, with everything they show, save and animate.
/// </summary>
[Collection("Layout reveal")]
public class LibraryRecordTests
{
    public static TheoryData<string, bool> Runs => new()
    {
        { "Flashcards", false }, { "Quiz", false }, { "MindMap", false }, { "Flashcards", true }, { "Quiz", true }, { "MindMap", true }
    };
    public static TheoryData<string, string> Files
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var kind in new[] { "Flashcards", "Quiz", "MindMap" })
                foreach (var file in new[] { "store", "list", "bare" }) data.Add(kind, file);
            data.Add("Flashcards", "cards");
            return data;
        }
    }

    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Library", name);
    private static string Stem(EditorDocumentKind kind) => kind == EditorDocumentKind.Flashcards ? "Flashcard" : kind.ToString();

    private static void Run(string kind, bool moving, Action<LibraryHand, LibraryRecorder, string> test) => PageActionsTests.Run((vm, folder) =>
    {
        var library = Path.Combine(folder, "library"); Directory.CreateDirectory(library);
        var hand = new LibraryHand(vm, Enum.Parse<EditorDocumentKind>(kind));
        using var record = new LibraryRecorder(hand, library, moving);
        test(hand, record, library);
    });

    /// <summary>With its cards still, and with a dashboard that moves them.</summary>
    [Theory] [MemberData(nameof(Runs))]
    public void A_library_does_what_it_did(string kind, bool moving) => Run(kind, moving, (hand, record, folder) =>
    {
        var vm = hand.Vm;
        object New(int seed, string title, Action<object>? change = null) => new Filled(seed).Make(hand.DocumentType, title, change);
        object I(string title) => hand.Item(title);
        Guid Id(string title) => LibraryHand.Id(hand.Item(title));
        void Tags(object d, params string[] tags) => Filled.Set(d, "Tags", tags.ToList());

        record.Step("opened", hand.Show);
        record.Rest(() => vm.IsActiveDashboardReady);

        // Making and editing.
        record.Step("the first one", () => { hand.Add(New(1, " Alpha ", d => Tags(d, "Biology", " cells "))); });
        record.Step("another", () => { hand.Add(New(5, "Beta", d => Tags(d, "Biology"))); });
        record.Step("three more", () =>
        {
            hand.Add(New(3, "Gamma")); hand.Add(New(9, "Delta", d => Filled.Set(d, "IsPinned", true)));
            hand.Add(New(7, "", d => { Tags(d); Filled.Set(d, "Schedules", new List<NoteScheduleEntry>()); }));
        });
        record.Rest();
        record.Step("edited", () => { hand.Add(New(6, "Beta", d => { Filled.Set(d, "Id", Id("Beta")); Filled.Set(d, "AiReviewNoticeDismissed", false); })); });
        record.Step("edited in its editor", () => hand.Commit(New(4, "Gamma", d => Filled.Set(d, "Id", Id("Gamma")))));
        record.Step("a new one from its editor", () => hand.Commit(New(2, "Epsilon")));
        record.Step("saved again", () => hand.Save());

        // Groups.
        record.Step("two grouped", () => { hand.Choose(I("Alpha"), I("Beta")); hand.Run(vm.GroupSelectedNotesCommand); vm.DashboardSelection.End(); });
        record.Step("two more", () => { hand.Choose(I("Gamma"), I("Delta")); hand.Run(vm.GroupSelectedNotesCommand); vm.DashboardSelection.End(); });
        record.Rest();
        record.Step("named", () => hand.Rename(hand.Groups[0]!, "  Nature "));
        record.Step("not named with nothing", () => hand.Rename(hand.Groups[0]!, " "));
        record.Step("the other named", () => hand.Rename(hand.Groups[1]!, "History"));
        record.Step("coloured", () => hand.Color(hand.Group("Nature"), "#FFE4E6"));
        record.Step("groups reordered", () => vm.TryReorderDashboardGroups([hand.Groups[0]!], hand.Groups[1]!, after: true));
        record.Step("one into a group", () => hand.Move(I("Epsilon"), hand.Group("Nature")));
        record.Step("where it already is", () => hand.Move(I("Epsilon"), hand.Group("Nature")));
        record.Step("one out of a group", () => hand.Ungroup(I("Gamma")));
        record.Step("from one group to another", () => hand.Move(I("Delta"), hand.Group("Nature")));
        record.Rest();

        // Favorites and reminders.
        record.Step("favorite", () => hand.Pin(I("Alpha")));
        record.Step("favorite among the ungrouped", () => hand.Pin(I("Gamma")));
        record.Step("no longer", () => hand.Pin(I("Delta")));
        record.Step("reminders", () => hand.Schedule(I("Gamma"), new() { ScheduledAt = new(2031, 2, 3, 10, 0, 0), Note = " later " }, new() { ScheduledAt = new(2031, 1, 3, 10, 0, 0), Note = "soon" }));
        record.Step("the same reminders", () => hand.Schedule(I("Gamma"), new() { ScheduledAt = new(2031, 1, 3, 10, 0, 0), Note = "soon" }, new() { ScheduledAt = new(2031, 2, 3, 10, 0, 0), Note = "later" }));
        record.Step("no reminders", () => hand.Schedule(I("Gamma")));

        // Order.
        foreach (var key in hand.Sorts.Select(s => s.Key).Append("last-modified-desc").Append("no such order").ToArray()) record.Step("sorted by " + key, () => hand.Sort(key));
        record.Step("dragged before another", () => vm.TryReorderDashboard([I("Epsilon")], I("Beta"), after: false));
        record.Step("dragged into a group beside one", () => vm.TryReorderDashboard([I(LibraryHand.Title(hand.Ungrouped.Cast<object>().Last()))], I("Beta"), after: true));
        record.Step("by title again", () => hand.Sort("title-asc"));

        // Finding.
        var deep = hand.Kind switch { EditorDocumentKind.Flashcards => "Answer 1", EditorDocumentKind.Quiz => "Explanation 1", _ => "Text 1" };
        foreach (var text in new[] { "a", deep, "cells", "nothing has this", "" }) { record.Step($"searched for '{text}'", () => hand.Search(text)); record.Rest(); }
        record.Step("by a tag", () => hand.Tag("Biology", true));
        record.Step("and another", () => hand.Tag("cells", true));
        record.Step("by no tags", () => hand.Run(vm.ClearTagFiltersCommand));
        foreach (var section in new[] { "section open", "groups open", "ungrouped open", "groups first", "groups", "ungrouped", "section" }) record.Step(section + " off", () => hand.Section(section, false));
        foreach (var section in new[] { "section", "groups", "ungrouped", "groups first" }) record.Step(section + " on", () => hand.Section(section, true));

        // Copies.
        record.Step("copied", () => hand.Duplicate(I("Gamma")));
        record.Step("copied in its group", () => hand.Duplicate(I("Alpha")));
        record.Rest();
        record.Step("chosen", () => hand.Choose(I("Beta"), I("Gamma"), I("Gamma (Copy)")));
        record.Step("chosen ones copied", () => hand.Run(vm.DuplicateSelectedNotesCommand));
        record.Step("chosen ones favorite", () => hand.Run(vm.PinSelectedNotesCommand));
        record.Step("and not", () => hand.Run(vm.UnpinSelectedNotesCommand));
        record.Step("renamed together", () => vm.TryRenameDashboardSelection([new(Id("Beta"), "Beta", "Beta two"), new(Id("Gamma"), "Gamma", "Gamma two")]));
        record.Step("only the grouped one chosen", () => { vm.DashboardSelection.Clear(); vm.DashboardSelection.Toggle(Id("Beta two")); });
        record.Step("taken out of its group", () => hand.Run(vm.RemoveSelectedFromGroupsCommand));
        record.Step("every one chosen", () => vm.DashboardSelection.SelectAll());
        record.Step("only copies chosen", () => { vm.DashboardSelection.Clear(); foreach (var copy in hand.Items.Cast<object>().Where(i => LibraryHand.Title(i).Contains("Copy")).ToArray()) vm.DashboardSelection.Toggle(LibraryHand.Id(copy)); });
        record.Step("deleted together", () => hand.Run(vm.DeleteSelectedNotesCommand));
        record.Step("done choosing", () => vm.DashboardSelection.End());
        record.Step("renamed alone", () => vm.TryRenameDashboardItem(I("Beta two"), new(Id("Beta two"), "Beta two", "Beta")));
        record.Rest();

        // The trash.
        record.Step("deleted", () => hand.Delete(I("Gamma two")));
        record.Step("deleted at once", () => hand.DeleteAtOnce(I("Delta")));
        record.Step("kept, its editor being open", () => { vm.EditorRemovalGuard = _ => false; hand.Delete(I("Alpha")); hand.DeleteAtOnce(I("Alpha")); hand.Disband(hand.Groups[0]!, delete: true); vm.EditorRemovalGuard = null; });
        record.Step("restored", () => hand.Restore(I("Delta")));
        record.Step("restored together", () => vm.RestoreTrashItems(vm.TrashedItems.Cast<TrashItemViewModel>().Take(2).ToList()));
        record.Step("gone for good", () => hand.Purge(hand.Trash[0]!));
        record.Step("restored from the panel", () => vm.RestoreTrashItem(vm.TrashedItems.Cast<TrashItemViewModel>().First()));
        record.Rest();

        // What the side panel does.
        record.Step("panel: renamed", () => vm.LibraryOf(hand.Kind)!.RenameItem(Id("Beta"), "Beta three"));
        record.Step("panel: moved", () => vm.LibraryOf(hand.Kind)!.MoveItems([Id("Beta three")], LibraryHand.Of<Guid>(hand.Groups[0]!, "GroupId")));
        record.Step("panel: moved beside", () => vm.LibraryOf(hand.Kind)!.MoveItems([Id("Beta three")], LibraryHand.Of<Guid>(hand.Groups[0]!, "GroupId"), Id("Alpha"), after: true));
        record.Step("panel: favorite", () => hand.Favorite(Id("Delta"), beside: Id("Alpha")));
        record.Step("panel: several favorites", () => vm.LibraryOf(hand.Kind)!.SetFavorites([Id("Beta three"), Id("Epsilon")], true));
        record.Step("panel: copied", () => vm.LibraryOf(hand.Kind)!.DuplicateItems([Id("Alpha")]));
        record.Step("panel: several copied", () => vm.LibraryOf(hand.Kind)!.DuplicateItems([Id("Delta"), Id("Epsilon")]));
        record.Step("panel: deleted", () => vm.LibraryOf(hand.Kind)!.TrashItems([Id("Alpha (Copy)"), Id("Delta")]));
        record.Rest();

        // A group's end.
        record.Step("one more group", () => { hand.Choose([.. hand.Ungrouped.Cast<object>().Take(2)]); hand.Run(vm.GroupSelectedNotesCommand); vm.DashboardSelection.End(); });
        record.Step("disbanded, its documents kept", () => hand.Disband(hand.Groups[^1]!, delete: false));
        record.Step("disbanded, its documents deleted", () => hand.Disband(hand.Groups[0]!, delete: true));
        record.Rest();

        // Back and forth.
        // (A step that can no longer be taken back is dropped, and the one before it is next.)
        for (var i = 0; i < 60; i++) record.Step("undone", () => vm.UndoStep(hand.Kind));
        record.Rest();
        for (var i = 0; i < 60; i++) record.Step("done again", () => vm.RedoStep(hand.Kind));
        record.Rest();

        // Imports, and one quickly made.
        record.Step("imported", () => hand.Import([New(11, "Imported one"), New(12, "Imported two", d => Tags(d, "new"))]));
        record.Quick("quickly made", () => hand.Run(vm.QuickAddDashboardItemCommand));
        record.Rest();

        // A file that cannot be written.
        using (new FileStream(Path.Combine(folder, hand.FileName), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            record.Step("not saved: edited", () => hand.Commit(New(13, "Imported one", d => Filled.Set(d, "Id", Id("Imported one")))));
            record.Step("not saved: new", () => hand.Commit(New(14, "Lost")));
            record.Step("not saved: renamed in the panel", () => vm.LibraryOf(hand.Kind)!.RenameItem(Id("Imported one"), "Lost"));
            record.Step("not saved: undone", () => vm.UndoStep(hand.Kind));
            record.Quick("not saved: quickly made", () => hand.Run(vm.QuickAddDashboardItemCommand));
            record.Rest();
        }
        record.Step("saved after all", () => hand.Save());
        record.File_();
        record.Step("its trash emptied", () => vm.EmptyTrash(hand.Kind));
        record.Settings(Stem(hand.Kind));
        record.Holds($"{kind}.{(moving ? "moving" : "still")}");
    });

    /// <summary>Files as earlier versions left them: what is read, and what is then saved.</summary>
    [Theory] [MemberData(nameof(Files))]
    public void A_file_reads_and_saves_as_it_did(string kind, string file) => Run(kind, false, (hand, record, folder) =>
    {
        var path = Path.Combine(folder, hand.FileName);
        if (file == "cards") File.Copy(Data("cards.json"), Path.Combine(folder, "flashcards.json"));
        else File.Copy(Data($"{kind}.{file}.json"), path);
        record.Step("opened", hand.Show);
        record.Rest(() => hand.Vm.IsActiveDashboardReady);
        record.File_();
        // Unchanged, it is not written again; changed, all of it is.
        var before = File.GetLastWriteTimeUtc(path);
        record.Step("saved", () => hand.Save()); Assert.Equal(before, File.GetLastWriteTimeUtc(path));
        record.Step("one renamed", () => hand.Items.Count > 0 && hand.Vm.LibraryOf(hand.Kind)!.RenameItem(LibraryHand.Id(hand.Items[0]!), "Renamed"));
        record.File_();
        record.Holds($"{kind}.reads-{file}");
    });

    [Theory] [InlineData("Flashcards")] [InlineData("Quiz")] [InlineData("MindMap")]
    public void An_import_into_an_empty_library_shows_it(string kind) => Run(kind, true, (hand, record, _) =>
    {
        record.Step("opened", hand.Show); record.Rest(() => hand.Vm.IsActiveDashboardReady);
        record.Step("imported nothing", () => hand.Import([]));
        var group = Guid.NewGuid();
        record.Step("imported", () => hand.Import(Enumerable.Range(1, 3).Select(i => new Filled(i).Make(hand.DocumentType, "Imported " + i, d => Filled.Set(d, "GroupId", i < 3 ? group : null)))));
        record.Rest(); record.File_();
        record.Holds($"{kind}.import");
    });
}
