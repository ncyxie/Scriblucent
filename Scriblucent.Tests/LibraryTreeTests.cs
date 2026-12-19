using System.Text.Json;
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
}
