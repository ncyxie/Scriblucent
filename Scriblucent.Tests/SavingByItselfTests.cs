using System.Text.Json;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>When an open document saves itself, and which of its earlier states its History keeps.</summary>
[Collection("Layout reveal")]
public class SavingByItselfTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    // ---- When ------------------------------------------------------------------------------------------

    [Fact] public void A_change_is_saved_after_a_pause_and_endless_typing_every_half_minute()
    {
        var clock = new SaveClock();
        Assert.Null(clock.Due);
        clock.Changed(1000); Assert.Equal(3000, clock.Due);
        clock.Changed(2500); Assert.Equal(4500, clock.Due);
        for (var now = 3000; now <= 40000; now += 500) clock.Changed(now);
        Assert.Equal(31000, clock.Due);
        clock.Taken(); Assert.Null(clock.Due);
        clock.Changed(50000); Assert.Equal(52000, clock.Due);
    }

    [Fact] public void Leaving_does_not_wait_for_the_pause_and_asks_for_nothing_when_nothing_changed()
    {
        var clock = new SaveClock();
        clock.Hurry(); Assert.Null(clock.Due);
        clock.Changed(1000); clock.Hurry(); Assert.Equal(1000, clock.Due);
        clock.Taken(); clock.Changed(5000); Assert.Equal(7000, clock.Due);
    }

    [Fact] public void A_failed_save_is_tried_again_by_itself_but_not_at_every_keystroke()
    {
        var clock = new SaveClock();
        clock.Changed(0); clock.Taken(); clock.Ended(false, 1000);
        Assert.Equal(11000, clock.Due);
        clock.Changed(4000); Assert.Equal(11000, clock.Due);
        clock.Changed(10500); Assert.Equal(12500, clock.Due);
        clock.Hurry(); Assert.Equal(11000, clock.Due);
        clock.Taken(); clock.Ended(true, 13000); Assert.Null(clock.Due);
        clock.Changed(14000); Assert.Equal(16000, clock.Due);
    }

    // ---- Which -----------------------------------------------------------------------------------------

    private static DocumentVersion At(DateTime time, string name = "") => new() { Timestamp = time, Title = name, Content = name };

    [Fact] public void The_opened_state_is_kept_then_one_every_ten_minutes()
    {
        var opened = DateTime.UtcNow.AddMinutes(-30);
        Assert.True(DocumentHistory.Keeps([], opened));
        Assert.True(DocumentHistory.Keeps([At(opened.AddMinutes(-1))], opened)); // kept in an earlier session: not this one's
        Assert.False(DocumentHistory.Keeps([At(DateTime.UtcNow.AddMinutes(-9))], opened));
        Assert.True(DocumentHistory.Keeps([At(DateTime.UtcNow.AddMinutes(-10.1))], opened));
        Assert.True(DocumentHistory.Keeps([At(DateTime.UtcNow)], null)); // made in one step
    }

    [Fact] public void The_opened_state_outlives_the_limit_and_versions_stay_in_order_whatever_the_clock_does()
    {
        var opened = DateTime.UtcNow.AddSeconds(5); // the computer's clock was set back since
        var history = new List<DocumentVersion> { At(opened.AddDays(-1), "older") };
        DocumentHistory.Add(history, At(default, "opened"), opened);
        for (var i = 0; i < DocumentHistory.MaxVersions + 20; i++) DocumentHistory.Add(history, At(default, "v" + i), opened);
        Assert.Equal(DocumentHistory.MaxVersions, history.Count);
        Assert.Equal("opened", history[0].Title);
        Assert.Equal(0, DocumentHistory.OpenedIndex(history, opened));
        Assert.Equal(history.Select(v => v.Timestamp).Order(), history.Select(v => v.Timestamp));
        Assert.Equal(history.Count, history.Select(v => v.Timestamp).Distinct().Count());
        Assert.Equal(-1, DocumentHistory.OpenedIndex(history, opened.AddDays(1)));
    }

    [Fact] public void A_note_keeps_its_title_and_tags_with_its_versions()
    {
        var note = new NoteDocument { Title = "Cells", Tags = ["biology"], Content = "one", ContentFormat = ScribDoc.Format };
        var opened = DateTime.UtcNow;
        bool Store(string content, string title, params string[] tags) => NoteContentSave.Apply(note, content, ScribDoc.Format, title, [.. tags], opened);
        Assert.False(Store("one", "Cells", "biology")); Assert.Empty(note.EditHistory);
        Assert.True(Store("one", "Cells and tissue")); Assert.True(Store("two", "Cells and tissue", "exam"));
        var version = Assert.Single(note.EditHistory);
        Assert.Equal(("one", "Cells"), (version.Content, version.Title)); Assert.Equal(["biology"], version.Tags!);
        Assert.Equal(("two", "Cells and tissue"), (note.Content, note.Title)); Assert.Equal(["exam"], note.Tags);
    }

    // ---- Flashcards, quizzes and mind maps -----------------------------------------------------------------

    private static ILibraryDocument Document(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => new FlashcardSetDocument { Title = "First", Tags = ["a"], Cards = [new() { Question = "Q1", Answer = "A1" }, new() { Question = "Q2", Answer = "A2" }] },
        EditorDocumentKind.Quiz => new QuizDocument { Title = "First", Tags = ["a"], Questions = [Question("Q1"), Question("Q2")] },
        _ => new MindMapDocument { Title = "First", Tags = ["a"], Root = new() { Text = "Q1", Children = [new() { Text = "Q2" }] } }
    };
    private static QuizQuestion Question(string text) => new() { Question = text, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = "Yes", IsCorrect = true }, new() { Text = "No" }] };
    private static ILibraryDocument Clone(ILibraryDocument document) => (ILibraryDocument)JsonSerializer.Deserialize(JsonSerializer.Serialize(document, document.GetType()), document.GetType())!;

    private static void SetText(ILibraryDocument document, string text)
    {
        if (document is FlashcardSetDocument set) typeof(FlashcardItem).GetProperty(nameof(FlashcardItem.Question))!.SetValue(set.Cards[0], text);
        else if (document is QuizDocument quiz) quiz.Questions[0].Question = text;
        else ((MindMapDocument)document).Root.Text = text;
    }
    private static void TakePartOut(ILibraryDocument document)
    {
        if (document is FlashcardSetDocument set) set.Cards.RemoveAt(1);
        else if (document is QuizDocument quiz) quiz.Questions.RemoveAt(1);
        else ((MindMapDocument)document).Root.Children.Clear();
    }

    /// <summary>As its editor saves it: a copy of what the library has, changed.</summary>
    private static ILibraryDocument Commit(IDocumentLibrary library, Guid id, Action<ILibraryDocument> change, DateTime? openedAt)
    {
        var copy = Clone(library.Find(id)!.Document); change(copy); bool? saved = null;
        library.CommitFromEditor(copy, result => saved = result, openedAt);
        Assert.True(library.FinishSaving(Limit)); Assert.True(saved);
        return library.Find(id)!.Document;
    }

    private static IDocumentLibrary Library(MainViewModel vm, EditorDocumentKind kind) { vm.Ready(kind); return vm.LibraryOf(kind)!; }
    private static ILibraryDocument Add(IDocumentLibrary library, EditorDocumentKind kind)
    {
        bool? saved = null; var document = Document(kind);
        library.CommitFromEditor(document, result => saved = result, DateTime.UtcNow); Assert.True(library.FinishSaving(Limit)); Assert.True(saved);
        return library.Find(document.Id)!.Document;
    }

    [Theory] [InlineData(EditorDocumentKind.Flashcards)] [InlineData(EditorDocumentKind.Quiz)] [InlineData(EditorDocumentKind.MindMap)]
    public void The_state_it_was_opened_in_and_what_was_deleted_can_be_brought_back(EditorDocumentKind kind) => PageActionsTests.Run((vm, folder) =>
    {
        var library = Library(vm, kind); var id = Add(library, kind).Id; var opened = DateTime.UtcNow;
        Assert.Empty(library.Versions(id));
        Commit(library, id, d => { SetText(d, "Edited"); d.Title = "Second"; d.Tags = ["b"]; }, opened);
        Commit(library, id, d => SetText(d, "Edited again"), opened);
        Assert.Equal("First", Assert.Single(library.Versions(id)).Title);
        Commit(library, id, TakePartOut, opened); // at once, whatever the ten minutes say
        Assert.Equal(2, library.Versions(id).Count);
        Assert.Contains("Q1", library.Describe(library.Versions(id)[0])); Assert.Contains("Edited again", library.Describe(library.Versions(id)[1]));
        // The library's own file and folder: none of it inside the documents.
        var stored = Directory.GetFiles(folder, "*-history.json", SearchOption.AllDirectories);
        Assert.Contains("\"File\"", File.ReadAllText(Assert.Single(stored)));
        Assert.All(Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Except(stored), file => Assert.DoesNotContain("\"First\"", File.ReadAllText(file)));

        bool? back = null; var version = library.Versions(id)[0];
        library.BringBack(id, version, result => back = result); Assert.True(library.FinishSaving(Limit)); Assert.True(back);
        var document = library.Find(id)!.Document;
        Assert.Equal(("First", "a", id), (document.Title, Assert.Single(document.Tags), document.Id));
        Assert.Equal(3, library.Versions(id).Count); // what it replaced
        Assert.Equal(library.Describe(version), library.Describe(new DocumentVersion { Content = JsonSerializer.Serialize(document, document.GetType()) }));
    });

    [Theory] [InlineData(EditorDocumentKind.Flashcards)] [InlineData(EditorDocumentKind.Quiz)] [InlineData(EditorDocumentKind.MindMap)]
    public void Versions_are_there_after_a_restart_and_a_damaged_file_costs_only_them(EditorDocumentKind kind) => PageActionsTests.Run((vm, folder) =>
    {
        var library = Library(vm, kind); var id = Add(library, kind).Id;
        Commit(library, id, d => SetText(d, "Edited"), DateTime.UtcNow);
        var before = library.Describe(Assert.Single(library.Versions(id)));
        IDocumentLibrary Restart()
        {
            var again = new MainViewModel(new AppSettings { EnableAiFeatures = false }, false, false) { PersistenceDirectoryOverride = vm.PersistenceDirectoryOverride };
            var read = again.LibraryOf(kind)!; read.Load();
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!read.IsReady && wait.Elapsed < Limit) { System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); Thread.Sleep(2); }
            Assert.True(read.IsReady); return read;
        }
        Assert.Equal(before, Restart().Describe(Assert.Single(Restart().Versions(id))));
        File.WriteAllText(Directory.GetFiles(folder, "*-history.json", SearchOption.AllDirectories).Single(), "{ torn");
        var damaged = Restart();
        Assert.NotNull(damaged.Find(id)); Assert.Empty(damaged.Versions(id));
    });

    [Theory] [InlineData(EditorDocumentKind.Flashcards)] [InlineData(EditorDocumentKind.Quiz)] [InlineData(EditorDocumentKind.MindMap)]
    public void How_it_is_looked_at_is_saved_but_is_no_edit(EditorDocumentKind kind) => PageActionsTests.Run((vm, _) =>
    {
        var library = Library(vm, kind); var id = Add(library, kind).Id; var edited = library.Find(id)!.Document.LastModified;
        void Panel(ILibraryDocument d) => d.IsEditorTagsPanelOpen = true;
        var now = Commit(library, id, Panel, DateTime.UtcNow);
        Assert.Equal(edited, now.LastModified); Assert.Empty(library.Versions(id));
        Assert.True(now.IsEditorTagsPanelOpen);
    });

    [Fact] public void Studying_makes_no_versions_and_survives_bringing_one_back() => PageActionsTests.Run((vm, _) =>
    {
        var due = new DateTime(2031, 2, 3); var opened = DateTime.UtcNow;
        var cards = Library(vm, EditorDocumentKind.Flashcards); var id = Add(cards, EditorDocumentKind.Flashcards).Id;
        Commit(cards, id, d => { var card = ((FlashcardSetDocument)d).Cards[0]; (card.IsKnown, card.DueDate, card.Repetitions) = (true, due, 4); }, opened);
        Assert.Empty(cards.Versions(id));
        Commit(cards, id, d => SetText(d, "Edited"), opened);
        Commit(cards, id, d => ((FlashcardSetDocument)d).Cards[0].Repetitions = 5, opened);
        cards.BringBack(id, Assert.Single(cards.Versions(id)), _ => { }); Assert.True(cards.FinishSaving(Limit));
        var known = ((FlashcardSetDocument)cards.Find(id)!.Document).Cards[0];
        Assert.Equal(("Q1", true, due, 5), (known.Question, known.IsKnown, known.DueDate, known.Repetitions));

        var quizzes = Library(vm, EditorDocumentKind.Quiz); var quiz = Add(quizzes, EditorDocumentKind.Quiz).Id;
        Commit(quizzes, quiz, d => { ((QuizDocument)d).Attempts.Add(new() { CorrectCount = 1 }); ((QuizDocument)d).Questions[0].LastAttemptCorrect = true; }, opened);
        Assert.Empty(quizzes.Versions(quiz));
        Commit(quizzes, quiz, d => SetText(d, "Edited"), opened);
        quizzes.BringBack(quiz, Assert.Single(quizzes.Versions(quiz)), _ => { }); Assert.True(quizzes.FinishSaving(Limit));
        var taken = (QuizDocument)quizzes.Find(quiz)!.Document;
        Assert.Equal(("Q1", true), (taken.Questions[0].Question, taken.Questions[0].LastAttemptCorrect)); Assert.Single(taken.Attempts);
    });

    [Fact] public void An_unreadable_version_changes_nothing() => PageActionsTests.Run((vm, _) =>
    {
        var library = Library(vm, EditorDocumentKind.Quiz); var id = Add(library, EditorDocumentKind.Quiz).Id; bool? back = null;
        library.BringBack(id, new DocumentVersion { Content = "{ torn" }, result => back = result);
        Assert.False(back); Assert.Equal("First", library.Find(id)!.Document.Title); Assert.Null(library.Describe(new DocumentVersion { Content = "{ torn" }));
    });

    /// <summary>Making every card on the screen anew took 43 ms after each save in a library of 2,000 notes.</summary>
    [Fact] public void A_saved_note_moves_among_the_cards_only_when_its_place_changed() => PageActionsTests.Run((vm, _) =>
    {
        var notes = new[] { "A", "B", "C" }.Select((name, i) => { var note = vm.CreateNoteForEditor(); (note.Document.Title, note.Document.LastModified) = (name, new DateTime(2030, 1, 1).AddDays(i)); return note; }).ToArray();
        vm.NotesView.Refresh(); vm.RefreshRecentNotes(); var made = 0; var recent = 0;
        vm.NotesView.CollectionChanged += (_, _) => made++; vm.RecentNotes.CollectionChanged += (_, _) => recent++;
        string Shown() => string.Concat(vm.NotesView.Cast<NoteCardViewModel>().Select(note => note.Title)) + " " + string.Concat(vm.RecentNotes.Select(note => note.Title));
        void Save(NoteCardViewModel note, int day)
        {
            var copy = EditorHosting.Clone(note.Document); copy.LastModified = new DateTime(2030, 1, day); var saved = false;
            vm.CommitEditorNote(note, copy, done => saved = done); Assert.True(vm.FinishSaving(Limit)); Assert.True(saved);
            var frame = new System.Windows.Threading.DispatcherFrame(); var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            end.Tick += (_, _) => { end.Stop(); frame.Continue = false; }; end.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        Assert.Equal("CBA CBA", Shown());
        Save(notes[2], 10); Assert.Equal(("CBA CBA", 0, 0), (Shown(), made, recent));
        Save(notes[0], 11); Assert.Equal("ACB ACB", Shown()); Assert.True(made > 0);
    });

    /// <summary>The check for changes once listed a node's fields by hand and had left out bold, italic, its
    /// colour, font, note and links: closing the map lost them.</summary>
    [Fact] public void Every_field_of_a_node_counts_as_a_change()
    {
        var kind = new MindMapKind(); var tried = 0;
        foreach (var property in typeof(MindMapNode).GetProperties().Where(p => p.CanWrite && p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), false).Length == 0))
        {
            var map = new MindMapDocument(); var before = kind.State(map); var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var now = property.GetValue(map.Root);
            property.SetValue(map.Root, type == typeof(string) ? now + "x" : type == typeof(bool) ? now is not true : type == typeof(double) ? (double)(now ?? 0d) + 3 : type == typeof(Guid) ? Guid.NewGuid()
                : type == typeof(List<string>) ? new List<string> { "x" } : type == typeof(List<Guid>) ? new List<Guid> { Guid.NewGuid() } : type == typeof(List<MindMapNode>) ? new List<MindMapNode> { new() } : Activator.CreateInstance(type));
            Assert.True(before != kind.State(map), property.Name + " would be lost."); tried++;
        }
        Assert.True(tried > 14, $"Only {tried} fields were tried.");
    }
}
