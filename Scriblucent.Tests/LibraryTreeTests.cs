using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>The side panel's other lists: flashcards, quizzes and mind maps, flat in their groups,
/// as their dashboards have them; and what disbanding one of their groups does to its items.</summary>
[Collection("Layout reveal")]
public class LibraryTreeTests
{
    public static TheoryData<string> Kinds => new() { "Flashcards", "Quiz", "MindMap" };

    private static EditorDocumentKind Kind(string name) => Enum.Parse<EditorDocumentKind>(name);

    private static Guid Add(MainViewModel vm, EditorDocumentKind kind, string title, bool pinned = false)
    {
        var id = Guid.NewGuid();
        switch (kind)
        {
            case EditorDocumentKind.Flashcards: vm.AddOrUpdateFlashcardSet(new FlashcardSetDocument { Id = id, Title = title, IsPinned = pinned }); break;
            case EditorDocumentKind.Quiz: vm.AddOrUpdateQuiz(new QuizDocument { Id = id, Title = title, IsPinned = pinned }); break;
            default: vm.AddOrUpdateMindMap(new MindMapDocument { Id = id, Title = title, IsPinned = pinned }); break;
        }
        return id;
    }

    private static void SortByTitle(MainViewModel vm)
    { vm.SelectedFlashcardSortOptionKey = vm.SelectedQuizSortOptionKey = vm.SelectedMindMapSortOptionKey = "title-asc"; }

    /// <summary>Alpha and Beta in the group "Biology", Gamma a favorite, Delta on its own.</summary>
    private static (PageTreeModel Tree, Guid Alpha, Guid Beta, Guid Gamma, Guid Delta) Build(MainViewModel vm, EditorDocumentKind kind)
    {
        SortByTitle(vm);
        var alpha = Add(vm, kind, "Alpha"); var beta = Add(vm, kind, "Beta"); var gamma = Add(vm, kind, "Gamma", pinned: true); var delta = Add(vm, kind, "Delta");
        DashboardGroups.Make(vm, MainViewModel.ScopeOf(kind), alpha, beta);
        switch (kind)
        {
            case EditorDocumentKind.Flashcards: Assert.True(vm.RenameFlashcardSetGroup(vm.FlashcardSetGroups[0], "Biology")); break;
            case EditorDocumentKind.Quiz: Assert.True(vm.RenameQuizGroup(vm.QuizGroups[0], "Biology")); break;
            default: Assert.True(vm.RenameMindMapGroup(vm.MindMapGroups[0], "Biology")); break;
        }
        var tree = new PageTreeModel(vm.TreeSource(kind)); tree.Attach();
        return (tree, alpha, beta, gamma, delta);
    }

    private static string Shape(PageTreeModel tree) => string.Join(" | ", tree.Rows.Select(r => r.Kind switch
    {
        PageRowKind.FavoritesHeader or PageRowKind.Favorite => "*" + r.Title,
        PageRowKind.Group => "#" + r.Title + (r.Expanded ? "" : $"({r.FoldedCount})"),
        PageRowKind.Empty => "(empty)",
        _ => new string('.', r.Depth) + r.Title
    }));

    private static PageRow Row(PageTreeModel tree, string title, PageRowKind kind = PageRowKind.Page) => tree.Rows.First(r => r.Kind == kind && r.Title == title);

    /// <summary>The dashboard's search waits for a pause in typing.</summary>
    private static void Until(Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, "The dashboard never filtered.");
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.SystemIdle);
            Thread.Sleep(10);
        }
    }

    [Theory] [MemberData(nameof(Kinds))]
    public void A_library_is_listed_flat_in_its_groups_with_its_own_icon(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (tree, alpha, _, _, _) = Build(vm, kind);
        Assert.Equal("*Favorites | *Gamma | #Biology | Alpha | Beta | #Ungrouped | Gamma | Delta", Shape(tree));
        Assert.Equal(kind switch { EditorDocumentKind.Flashcards => "Flashcards", EditorDocumentKind.Quiz => "Quizzes", _ => "MindMaps" }, Row(tree, "Alpha").Icon);
        Assert.Equal(TreeSourceState.Listed, tree.State); Assert.False(tree.Nests);

        // The document in front; found by its title; nothing unfolds under a row.
        tree.SetCurrent(alpha); Assert.True(Row(tree, "Alpha").IsCurrent);
        tree.Right(Row(tree, "Alpha")); Assert.DoesNotContain("(empty)", Shape(tree));
        Assert.Same(Row(tree, "Biology", PageRowKind.Group), tree.Left(Row(tree, "Alpha")));
        tree.Search("et"); Assert.Equal("#Biology | Beta", Shape(tree));
        tree.Search(""); Assert.StartsWith("*Favorites", Shape(tree));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Nothing_lands_inside_a_row_that_holds_nothing(string name) => PageActionsTests.Run((vm, _) =>
    {
        var (tree, _, _, _, delta) = Build(vm, Kind(name));
        var over = tree.Rows.IndexOf(Row(tree, "Alpha"));
        foreach (var (at, expected) in new[] { (.1, PageDropKind.Before), (.45, PageDropKind.Before), (.5, PageDropKind.After), (.55, PageDropKind.After), (.9, PageDropKind.After) })
            Assert.Equal(expected, tree.ResolveDrop(over, at, [delta], fromFavorites: false).Kind);
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void The_list_hears_of_what_it_shows_and_of_nothing_else(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (tree, _, _, _, delta) = Build(vm, kind);
        var heard = 0; tree.Invalidated += () => heard++;
        void Save() { switch (kind) { case EditorDocumentKind.Flashcards: vm.SaveFlashcardSets(); break; case EditorDocumentKind.Quiz: vm.SaveQuizzes(); break; default: vm.SaveMindMaps(); break; } }
        Save(); Assert.Equal(0, heard);

        // The notes have nothing to do with it.
        vm.CreateNoteForEditor(); Assert.Equal(0, heard);

        Add(vm, kind, "Epsilon"); Assert.True(heard > 0); tree.Refresh();
        Assert.Contains("Epsilon", Shape(tree)); heard = 0;

        switch (vm.LibraryItem(kind, delta))
        {
            case FlashcardSetViewModel set: set.Document.Title = "Zeta"; set.Document.LastModified = DateTime.Now.AddMinutes(1); break;
            case QuizViewModel quiz: quiz.Document.Title = "Zeta"; quiz.Document.LastModified = DateTime.Now.AddMinutes(1); break;
            case MindMapViewModel map: map.Document.Title = "Zeta"; map.Document.LastModified = DateTime.Now.AddMinutes(1); break;
        }
        Save(); Assert.True(heard > 0); tree.Refresh(); Assert.EndsWith("Epsilon | Zeta", Shape(tree));

        // Away, it hears nothing; back, it catches up.
        tree.Detach(); heard = 0; Add(vm, kind, "Eta"); Assert.Equal(0, heard);
        tree.Attach(); Assert.Contains("Eta", Shape(tree));

        // Sorted the other way on the dashboard, so it is here.
        vm.SelectedFlashcardSortOptionKey = vm.SelectedQuizSortOptionKey = vm.SelectedMindMapSortOptionKey = "title-desc";
        tree.Refresh(); Assert.Contains("#Biology | Beta | Alpha", Shape(tree));
    });

    [Fact] public void A_search_on_the_dashboard_hides_nothing_from_the_panel() => PageActionsTests.Run((vm, _) =>
    {
        var (tree, _, _, _, _) = Build(vm, EditorDocumentKind.Flashcards); var before = Shape(tree);
        vm.FlashcardSearchQuery = "Delta"; Until(() => vm.FlashcardSetGroups.Count == 0);
        tree.Detach(); tree.Attach(); Assert.Equal(before, Shape(tree));

        var a = vm.CreateNoteForEditor(); var b = vm.CreateNoteForEditor(); var c = vm.CreateNoteForEditor();
        foreach (var (page, title) in new[] { (a, "Cells"), (b, "Genetics"), (c, "Journal") }) vm.RenamePage(page.Document.Id, title);
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id);
        var pages = new PageTreeModel(vm); pages.Attach(); Assert.Contains("Cells", Shape(pages));
        var id = a.Document.GroupId!.Value;
        vm.SearchQuery = "Journal"; Until(() => vm.NoteGroups.Count == 0);
        vm.SaveNotes(); pages.Detach(); pages.Attach(); pages.Refresh(); Assert.Contains("Cells", Shape(pages)); Assert.Contains("Genetics", Shape(pages));
        // Its header's menu still acts on it.
        Assert.True(vm.RenameGroup(vm.PageGroup(id)!, "Biology")); pages.Refresh(); Assert.Contains("#Biology", Shape(pages));
    });

    [Fact] public void Each_list_keeps_its_own_folds_and_the_notes_keep_theirs() => PageActionsTests.Run((vm, _) =>
    {
        var (cards, _, _, _, _) = Build(vm, EditorDocumentKind.Flashcards); var (quizzes, _, _, _, _) = Build(vm, EditorDocumentKind.Quiz);
        cards.ToggleExpanded(Row(cards, "Biology", PageRowKind.Group)); cards.ToggleExpanded(cards.Rows[0]);
        Assert.Equal("*Favorites | #Biology(2) | #Ungrouped | Gamma | Delta", Shape(cards));
        Assert.Contains("#Biology | Alpha", Shape(quizzes));
        vm.PagesPanelKind = EditorDocumentKind.Quiz;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.SystemIdle);

        var saved = AppSettingsService.Load();
        Assert.Equal("Quiz", saved.PagesPanelKind); Assert.Empty(saved.FoldedPageGroups ?? []); Assert.False(saved.FavoritesFolded);
        Assert.Single(saved.PagesPanelLists!["Flashcards"].FoldedGroups); Assert.True(saved.PagesPanelLists["Flashcards"].FavoritesFolded);
        var again = new PageTreeModel(vm.TreeSource(EditorDocumentKind.Flashcards)); again.Attach(); Assert.Equal(Shape(cards), Shape(again));

        // A settings file that names no such kind opens on the notes.
        saved.PagesPanelKind = "Poster"; AppSettingsService.Save(saved);
        Assert.Equal(EditorDocumentKind.Note, new MainViewModel(saved, false, false).PagesPanelKind);
    });

    [Fact] public void An_empty_library_says_so_and_one_not_read_yet_is_loading() => PageActionsTests.Run((vm, _) =>
    {
        var source = vm.TreeSource(EditorDocumentKind.Quiz);
        Assert.Equal(TreeSourceState.Loading, source.State);
        Build(vm, EditorDocumentKind.Flashcards); Assert.Equal(TreeSourceState.Loading, source.State);
        typeof(MainViewModel).GetField("_isQuizzesDashboardReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(vm, true);
        Assert.Equal(TreeSourceState.Empty, source.State);
    });

    [Fact] public void What_the_panel_reads_of_a_document_is_not_written_to_its_file()
    {
        foreach (var json in new[] { JsonSerializer.Serialize(new FlashcardSetDocument()), JsonSerializer.Serialize(new QuizDocument()), JsonSerializer.Serialize(new MindMapDocument()) })
        {
            using var read = JsonDocument.Parse(json);
            Assert.False(read.RootElement.TryGetProperty("Icon", out _)); Assert.False(read.RootElement.TryGetProperty("ParentNoteId", out _));
        }
    }

    // ---- Disbanding a group with its items --------------------------------------------------------

    private static void Disband(MainViewModel vm, EditorDocumentKind kind, bool delete)
    {
        switch (kind)
        {
            case EditorDocumentKind.Flashcards: vm.DisbandFlashcardSetGroup(vm.FlashcardSetGroups[0], delete); break;
            case EditorDocumentKind.Quiz: vm.DisbandQuizGroup(vm.QuizGroups[0], delete); break;
            default: vm.DisbandMindMapGroup(vm.MindMapGroups[0], delete); break;
        }
    }

    private static List<Guid> Ids(MainViewModel vm, EditorDocumentKind kind, bool trash)
        => vm.DashboardOrderItems(MainViewModel.ScopeOf(kind), trash).Select(item => MainViewModel.DashboardOrderItem.From(item).Id).ToList();

    [Theory] [MemberData(nameof(Kinds))]
    public void Disbanding_a_group_and_deleting_its_items_puts_them_in_the_trash(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, beta, gamma, delta) = Build(vm, kind);
        IReadOnlyList<EditorDocumentKey>? asked = null;

        // An open document with changes: its person says no, and nothing happens.
        vm.EditorRemovalGuard = keys => { asked = keys; return false; };
        Disband(vm, kind, delete: true);
        Assert.Equal(new[] { alpha, beta }.Order(), asked!.Select(k => k.Id).Order()); Assert.All(asked!, k => Assert.Equal(kind, k.Kind));
        Assert.Equal(4, Ids(vm, kind, trash: false).Count); Assert.Empty(Ids(vm, kind, trash: true));

        vm.EditorRemovalGuard = _ => true;
        Disband(vm, kind, delete: true);
        Assert.Equal(new[] { gamma, delta }.Order(), Ids(vm, kind, trash: false).Order());
        Assert.Equal(new[] { alpha, beta }.Order(), Ids(vm, kind, trash: true).Order());
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Disbanding_a_group_and_keeping_its_items_deletes_nothing(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (tree, _, _, _, _) = Build(vm, kind);
        Disband(vm, kind, delete: false); tree.Refresh();
        Assert.Empty(Ids(vm, kind, trash: true)); Assert.DoesNotContain("#Biology", Shape(tree)); Assert.Contains("Alpha", Shape(tree));
    });

    // ---- Quick edits, undone and redone ------------------------------------------------------------

    /// <summary>The steps that set a test up forgotten: its own are all there is.</summary>
    private static void Settled(MainViewModel vm)
    {
        var histories = typeof(MainViewModel).GetField("_libraryHistories", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        ((System.Collections.IDictionary)histories).Clear();
    }

    private static string Titles(MainViewModel vm, EditorDocumentKind kind, bool trash = false)
        => string.Join(",", vm.DashboardOrderItems(MainViewModel.ScopeOf(kind), trash).Select(item => item switch
        { FlashcardSetViewModel s => s.Title, QuizViewModel q => q.Title, MindMapViewModel m => m.Title, _ => "?" }).Order(StringComparer.Ordinal));

    /// <summary>What the dashboard shows of its groups.</summary>
    private static string Dashboard(MainViewModel vm, EditorDocumentKind kind) => string.Join(" | ", kind switch
    {
        EditorDocumentKind.Flashcards => vm.FlashcardSetGroups.Select(g => $"{g.Name}: {string.Join(",", g.Sets.Select(s => s.Title))}"),
        EditorDocumentKind.Quiz => vm.QuizGroups.Select(g => $"{g.Name}: {string.Join(",", g.Quizzes.Select(s => s.Title))}"),
        _ => vm.MindMapGroups.Select(g => $"{g.Name}: {string.Join(",", g.MindMaps.Select(s => s.Title))}")
    });

    private static string Saved(string folder, EditorDocumentKind kind) => File.ReadAllText(Directory.GetFiles(Path.Combine(folder, "library"), kind switch
    { EditorDocumentKind.Flashcards => "flashcard-sets.json", EditorDocumentKind.Quiz => "quizzes.json", _ => "mind-maps.json" }, SearchOption.AllDirectories).Single());

    public static TheoryData<string, string> Edits
    {
        get
        {
            var all = new TheoryData<string, string>();
            foreach (var kind in new[] { "Flashcards", "Quiz", "MindMap" })
                foreach (var edit in new[] { "rename", "favorite", "unfavorite", "favorites", "out of group", "into group", "reorder", "drop on favorites", "duplicate", "duplicate several", "trash", "trash several",
                    "group name", "group colour", "disband", "disband and delete" }) all.Add(kind, edit);
            return all;
        }
    }

    /// <summary>Each edit changes the list, the dashboard and the file; undo puts all three back as
    /// they were, and redo does the edit again.</summary>
    [Theory] [MemberData(nameof(Edits))]
    public void An_edit_is_undone_and_redone(string name, string edit) => PageActionsTests.Run((vm, folder) =>
    {
        var kind = Kind(name); var (tree, alpha, beta, gamma, delta) = Build(vm, kind);
        Guid group = tree.Rows.First(r => r.Kind == PageRowKind.Group && r.Title == "Biology").Id;
        Settled(vm);
        string State()
        {
            tree.Refresh();
            var colours = string.Join(",", vm.TreeSource(kind).PageGroups().Select(g => g.Color));
            return $"{Shape(tree)} ## {Dashboard(vm, kind)} ## {colours} ## {Titles(vm, kind, trash: true)}";
        }
        var before = State(); var notes = vm.Notes.Count;

        switch (edit)
        {
            case "rename": Assert.True(vm.RenameLibraryItem(kind, alpha, "  Omega ")); break;
            case "favorite": Assert.True(vm.SetLibraryFavorite(kind, delta, true)); break;
            case "unfavorite": Assert.True(vm.SetLibraryFavorite(kind, gamma, false)); break;
            case "favorites": Assert.True(vm.SetLibraryFavorites(kind, [delta, gamma, alpha], true)); break;
            case "out of group": Assert.True(vm.MoveLibraryItems(kind, [alpha], null)); break;
            case "into group": Assert.True(vm.MoveLibraryItems(kind, [gamma, delta], group)); break;
            case "reorder": Assert.True(tree.ApplyDrop(tree.ResolveDrop(tree.Rows.IndexOf(Row(tree, "Alpha")), .2, [delta], false), [delta])); break;
            case "drop on favorites": Assert.True(tree.ApplyDrop(tree.ResolveDrop(1, .9, [alpha, delta], false), [alpha, delta])); break;
            case "duplicate": Assert.True(vm.DuplicateLibraryItems(kind, [alpha])); break;
            case "duplicate several": Assert.True(vm.DuplicateLibraryItems(kind, [alpha, delta])); break;
            case "trash": Assert.True(vm.TrashLibraryItems(kind, [beta])); break;
            case "trash several": Assert.True(vm.TrashLibraryItems(kind, [alpha, gamma])); break;
            case "group name": vm.NameGroup(vm.GroupOf(kind, group)!, "Cells"); break;
            case "group colour": vm.ColorGroup(vm.GroupOf(kind, group)!, "#ECFDF3"); break;
            case "disband": vm.DisbandAnyGroup(vm.GroupOf(kind, group)!, deleteItems: false); break;
            default: vm.DisbandAnyGroup(vm.GroupOf(kind, group)!, deleteItems: true); break;
        }
        var after = State(); Assert.NotEqual(before, after);
        // One step, whatever it took; the notes have none of it.
        for (var round = 0; round < 2; round++)
        {
            var saved = Saved(folder, kind);
            Assert.True(vm.UndoStep(kind));
            var undone = State();
            // A copy undone waits in the trash, where redo finds it.
            if (edit.StartsWith("duplicate")) { Assert.Equal(before[..before.LastIndexOf("## ")], undone[..undone.LastIndexOf("## ")]); Assert.NotEqual("", Titles(vm, kind, trash: true)); }
            else Assert.Equal(before, undone);
            Assert.NotEqual(saved, Saved(folder, kind));
            Assert.False(vm.UndoStep(kind));
            Assert.True(vm.RedoStep(kind)); Assert.Equal(after, State()); Assert.False(vm.RedoStep(kind));
        }
        Assert.Equal(notes, vm.Notes.Count);
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Undo_in_one_list_never_reaches_another(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var other = kind == EditorDocumentKind.Quiz ? EditorDocumentKind.MindMap : EditorDocumentKind.Quiz;
        var (_, alpha, _, _, _) = Build(vm, kind); var (_, elsewhere, _, _, _) = Build(vm, other); Settled(vm);
        vm.RenameLibraryItem(kind, alpha, "Omega"); vm.RenameLibraryItem(other, elsewhere, "Sigma");
        var note = vm.CreateNoteForEditor(); vm.RenamePage(note.Document.Id, "Cells");

        Assert.True(vm.UndoStep(kind)); Assert.False(vm.UndoStep(kind));
        Assert.Contains("Alpha", Titles(vm, kind)); Assert.Contains("Sigma", Titles(vm, other)); Assert.Equal("Cells", note.Title);
        Assert.True(vm.UndoStep(EditorDocumentKind.Note)); Assert.NotEqual("Cells", note.Title); Assert.Contains("Sigma", Titles(vm, other));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void What_the_dashboard_did_is_undone_the_same_way(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (tree, alpha, beta, gamma, delta) = Build(vm, kind); Settled(vm);
        string State() { tree.Refresh(); return Shape(tree) + Titles(vm, kind, trash: true); }
        var start = State();
        void Undoes(Action change)
        {
            change(); var changed = State(); Assert.NotEqual(start, changed);
            Assert.True(vm.UndoStep(kind), "Nothing to undo"); Assert.Equal(start, State());
            Assert.True(vm.RedoStep(kind)); Assert.Equal(changed, State()); Assert.True(vm.UndoStep(kind)); Assert.Equal(start, State());
        }
        object Item(Guid id) => vm.LibraryItem(kind, id)!;
        Undoes(() => { switch (Item(delta)) { case FlashcardSetViewModel s: vm.ToggleFlashcardSetPin(s); break; case QuizViewModel q: vm.ToggleQuizPin(q); break; case MindMapViewModel m: vm.ToggleMindMapPin(m); break; } });
        Undoes(() => { switch (Item(alpha)) { case FlashcardSetViewModel s: vm.RemoveFlashcardSetFromGroup(s); break; case QuizViewModel q: vm.RemoveQuizFromGroup(q); break; case MindMapViewModel m: vm.RemoveMindMapFromGroup(m); break; } });
        Undoes(() => { switch (Item(delta)) { case FlashcardSetViewModel s: vm.RequestDeleteFlashcardSet(s); break; case QuizViewModel q: vm.RequestDeleteQuiz(q); break; case MindMapViewModel m: vm.RequestDeleteMindMap(m); break; } });
        Undoes(() => Assert.True(vm.TryRenameDashboardItem(Item(beta), new RenameChange(beta, "Beta", "Better"))));
        Undoes(() => Assert.True(vm.TryReorderDashboard([Item(beta)], Item(alpha), after: false)));
        // Chosen there.
        void Chosen(Action<MainViewModel> act, params Guid[] ids)
        { vm.DashboardSelection.Begin(ids[0]); foreach (var id in ids.Skip(1)) vm.DashboardSelection.Toggle(id); act(vm); if (vm.IsMassSelectMode) vm.DashboardSelection.End(); }
        Undoes(() => Chosen(v => v.DeleteSelectedNotesCommand.Execute(null), alpha, gamma));
        Undoes(() => Chosen(v => v.GroupSelectedNotesCommand.Execute(null), gamma, delta));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void A_change_that_cannot_be_saved_is_not_made(string name) => PageActionsTests.Run((vm, folder) =>
    {
        var kind = Kind(name); var (tree, alpha, _, _, delta) = Build(vm, kind); vm.RenameLibraryItem(kind, delta, "Dune");
        Settled(vm); Assert.True(vm.RenameLibraryItem(kind, delta, "Delta")); tree.Refresh(); var before = Shape(tree);
        var path = Directory.GetFiles(Path.Combine(folder, "library"), "*.json", SearchOption.AllDirectories).Single(p => File.ReadAllText(p).Contains("Biology"));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => vm.RenameLibraryItem(kind, alpha, "Omega")); tree.Refresh(); Assert.Equal(before, Shape(tree));
            Assert.Throws<IOException>(() => vm.TrashLibraryItems(kind, [alpha])); tree.Refresh(); Assert.Equal(before, Shape(tree)); Assert.Equal("", Titles(vm, kind, trash: true));
            Assert.Throws<IOException>(() => vm.MoveLibraryItems(kind, [delta], null, alpha)); tree.Refresh(); Assert.Equal(before, Shape(tree));
            Assert.Throws<IOException>(() => vm.UndoStep(kind)); tree.Refresh(); Assert.Equal(before, Shape(tree));
        }
        // The step was kept, and works once the file can be written.
        Assert.True(vm.UndoStep(kind)); tree.Refresh(); Assert.Contains("Dune", Shape(tree));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void An_open_document_is_asked_about_before_it_leaves(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, _, _, _) = Build(vm, kind); Settled(vm);
        Assert.True(vm.DuplicateLibraryItems(kind, [alpha]));
        vm.EditorRemovalGuard = _ => false;
        Assert.False(vm.TrashLibraryItems(kind, [alpha])); Assert.Equal("", Titles(vm, kind, trash: true));
        Assert.False(vm.UndoStep(kind)); Assert.Equal("", Titles(vm, kind, trash: true));
        vm.EditorRemovalGuard = _ => true;
        Assert.True(vm.UndoStep(kind)); Assert.NotEqual("", Titles(vm, kind, trash: true));
    });

    /// <summary>What was done to a document since (its editor saved it) is kept when an older step is undone.</summary>
    [Fact] public void Undo_keeps_what_was_written_since() => PageActionsTests.Run((vm, _) =>
    {
        var (_, alpha, _, _, _) = Build(vm, EditorDocumentKind.Quiz); Settled(vm);
        vm.SetLibraryFavorite(EditorDocumentKind.Quiz, alpha, true);
        var quiz = EditorHosting.Clone(((QuizViewModel)vm.LibraryItem(EditorDocumentKind.Quiz, alpha)!).Document);
        quiz.Title = "Typed in its editor"; quiz.PassingScorePercent = 73; Assert.True(vm.CommitEditorQuiz(quiz));
        Assert.True(vm.UndoStep(EditorDocumentKind.Quiz));
        var now = ((QuizViewModel)vm.LibraryItem(EditorDocumentKind.Quiz, alpha)!).Document;
        Assert.False(now.IsPinned); Assert.Equal("Typed in its editor", now.Title); Assert.Equal(73, now.PassingScorePercent);
    });

    [Fact] public void Undo_drops_a_step_whose_document_was_deleted_for_good() => PageActionsTests.Run((vm, _) =>
    {
        var (_, alpha, _, _, _) = Build(vm, EditorDocumentKind.MindMap); Settled(vm);
        Assert.True(vm.TrashLibraryItems(EditorDocumentKind.MindMap, [alpha])); vm.TrashedMindMaps.Clear();
        Assert.False(vm.UndoStep(EditorDocumentKind.MindMap)); Assert.Equal("Beta,Delta,Gamma", Titles(vm, EditorDocumentKind.MindMap));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Move_to_offers_the_other_groups_only(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, beta, gamma, delta) = Build(vm, kind); var source = vm.TreeSource(kind);
        string To(params Guid[] ids) => string.Join(",", PageMoveDestinations.Groups(source, ids).Select(p => p.Title));
        Assert.Equal("Ungrouped", To(alpha)); Assert.Equal("Ungrouped", To(alpha, beta)); Assert.Equal("Biology", To(delta)); Assert.Equal("Biology,Ungrouped", To(alpha, gamma));
        Assert.Equal("Biology", PageMoveDestinations.Search(PageMoveDestinations.Groups(source, [delta]), "bio").Single().Title);
        vm.DisbandAnyGroup(vm.GroupOf(kind, PageMoveDestinations.Groups(source, [delta])[0].Group!.Value)!, deleteItems: false); Assert.Equal("", To(delta));
    });

    /// <summary>Cards to review: each set's own number, a folded group's together, nothing for what
    /// is not due yet; followed as cards are reviewed, moved or deleted.</summary>
    [Fact]
    public void Flashcards_to_review_are_counted_on_their_rows() => PageActionsTests.Run((vm, _) =>
    {
        var (tree, alpha, beta, gamma, _) = Build(vm, EditorDocumentKind.Flashcards);
        FlashcardItem Card(int? days) => new() { Question = "?", DueDate = days is int d ? DateTime.Now.AddDays(d) : null };
        void Cards(Guid id, params FlashcardItem[] cards)
        {
            var known = vm.FlashcardSets.First(s => s.Document.Id == id).Document;
            vm.AddOrUpdateFlashcardSet(new FlashcardSetDocument { Id = id, Title = known.Title, GroupId = known.GroupId, IsPinned = known.IsPinned, Cards = [.. cards] }); tree.Refresh();
        }
        string Due() => string.Join(" ", tree.Rows.Where(r => r.Due > 0).Select(r => $"{r.Title}:{r.Due}"));
        var told = 0; vm.FlashcardsDueChanged += (_, _) => told++;
        Assert.Equal("", Due()); Assert.Equal(0, vm.FlashcardsDue());

        // New, overdue and today's count; tomorrow's does not.
        Cards(alpha, Card(null), Card(-3), Card(0), Card(1)); Cards(beta, Card(0)); Cards(gamma, Card(2));
        Assert.Equal("Alpha:3 Beta:1", Due()); Assert.Equal(4, vm.FlashcardsDue()); Assert.True(told > 0);
        Assert.Equal(vm.FlashcardSets.First(s => s.Document.Id == alpha).DueCount, Row(tree, "Alpha").Due);

        // Folded, the group says so for them; unfolded, they do.
        tree.ToggleExpanded(Row(tree, "Biology", PageRowKind.Group)); Assert.Equal("Biology:4", Due());
        tree.ToggleExpanded(Row(tree, "Biology", PageRowKind.Group)); Assert.Equal("Alpha:3 Beta:1", Due());
        tree.Search("alp"); Assert.Equal("Alpha:3", Due()); tree.Search("");

        // A favorite's shortcut too; folded, Favorites.
        Cards(gamma, Card(0)); Assert.Equal("Gamma:1 Alpha:3 Beta:1 Gamma:1", Due());
        tree.ToggleExpanded(tree.Rows[0]); Assert.StartsWith("Favorites:1 ", Due()); tree.ToggleExpanded(tree.Rows[0]);

        // Reviewed only (nothing else of the set changed), and looked at again: followed.
        var set = vm.FlashcardSets.First(s => s.Document.Id == beta).Document; set.Cards[0].DueDate = DateTime.Now.AddDays(4);
        vm.CheckFlashcardsDue(); tree.Refresh(); Assert.Equal("Gamma:1 Alpha:3 Gamma:1", Due());

        // In the trash, nothing is waiting.
        Assert.True(vm.TrashLibraryItems(EditorDocumentKind.Flashcards, [alpha])); tree.Refresh();
        Assert.Equal("Gamma:1 Gamma:1", Due()); Assert.Equal(1, vm.FlashcardsDue());
        Assert.True(vm.UndoStep(EditorDocumentKind.Flashcards)); tree.Refresh(); Assert.Equal(4, vm.FlashcardsDue());
    });

    [Fact]
    public void Nothing_else_is_ever_due() => PageActionsTests.Run((vm, _) =>
    {
        foreach (var kind in new[] { EditorDocumentKind.Quiz, EditorDocumentKind.MindMap })
        { var (tree, _, _, _, _) = Build(vm, kind); Assert.All(tree.Rows, row => Assert.Equal(0, row.Due)); }
        Assert.False(vm.TreeSource(EditorDocumentKind.Note).CountsDue);
    });

    /// <summary>The panel's menu and the dashboard's card offer the same things, in the same order and words.</summary>
    [Theory] [InlineData("Flashcards")] [InlineData("Quizzes")] [InlineData("MindMaps")]
    public void The_panels_menu_is_the_dashboard_cards(string page)
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Scriblucent", "Scriblucent.csproj"))) folder = Path.GetDirectoryName(folder)!;
        var xaml = File.ReadAllText(Path.Combine(folder, "Scriblucent", "Views", "Dashboards", page + "DashboardPage.xaml"));
        var menus = Regex.Matches(xaml, "<ContextMenu .*?</ContextMenu>", RegexOptions.Singleline).Select(m => m.Value).Where(m => m.Contains("[OpenInNewTab]")).ToList();
        Assert.Equal(2, menus.Count);
        var expected = string.Join("|", PageActionCatalog.ItemMenu(grouped: true).Select(group => string.Join(",", group.Select(action =>
            action == PageAction.Delete && page == "Flashcards" ? "DeleteFlashcardSet" : PageActionCatalog.HeaderKey(action, favorite: false)))));
        foreach (var menu in menus)
        {
            var offered = string.Join(",", Regex.Matches(menu, @"<Separator|\[(\w+)\]").Select(m => m.Groups[1].Success ? m.Groups[1].Value : "|"));
            // The card says Pin and Unpin, one of them showing; both read as the favorites' words.
            Assert.Equal(expected, offered.Replace("Pin,Unpin", "AddToFavorites").Replace(",|,", "|"));
        }
        foreach (var culture in new[] { "en", "lt" })
        {
            var words = (string key) => new System.Resources.ResourceManager("Scriblucent.Resources.Strings", typeof(MainViewModel).Assembly).GetString(key, System.Globalization.CultureInfo.GetCultureInfo(culture));
            Assert.Equal(words("AddToFavorites"), words("Pin")); Assert.Equal(words("RemoveFromFavorites"), words("Unpin"));
        }
    }
}
