using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scriblucent.Library;
using Scriblucent.Localization;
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
        var document = LibraryKit.Item(kind, title, pinned: pinned).Document;
        document.Id = Guid.NewGuid();
        switch (document)
        {
            case FlashcardSetDocument set: vm.FlashcardSets.AddOrUpdate(set); break;
            case QuizDocument quiz: vm.Quizzes.AddOrUpdate(quiz); break;
            case MindMapDocument map: vm.MindMaps.AddOrUpdate(map); break;
        }
        return document.Id;
    }

    private static void SortByTitle(MainViewModel vm)
    { vm.FlashcardSets.SortKey = vm.Quizzes.SortKey = vm.MindMaps.SortKey = "title-asc"; }

    /// <summary>Alpha and Beta in the group "Biology", Gamma a favorite, Delta on its own.</summary>
    private static (PageTreeModel Tree, Guid Alpha, Guid Beta, Guid Gamma, Guid Delta) Build(MainViewModel vm, EditorDocumentKind kind)
    {
        SortByTitle(vm);
        var alpha = Add(vm, kind, "Alpha"); var beta = Add(vm, kind, "Beta"); var gamma = Add(vm, kind, "Gamma", pinned: true); var delta = Add(vm, kind, "Delta");
        DashboardGroups.Make(vm, Scriblucent.Library.DocumentKinds.Scope(kind), alpha, beta);
        var library = vm.LibraryOf(kind)!; Assert.True(library.RenameGroup(library.Groups[0], "Biology"));
        var tree = new PageTreeModel(vm.LibraryOf(kind)); tree.Attach();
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
    public void A_card_dropped_on_a_cards_middle_makes_a_group_with_it(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, beta, gamma, delta) = Build(vm, kind); var library = vm.LibraryOf(kind)!;
        var adapter = vm.CreateDashboardReorderAdapter(groups: false);
        ILibraryItem Item(Guid id) => library.InOrder.Single(item => item.Document.Id == id);
        string Now() => string.Join(" | ", library.Groups.Select(group => $"{group.Name}: {string.Join(",", group.Items.Select(item => ((ILibraryItem)item).Document.Title).Order())}"));
        // One of its own group has no middle: only the places beside it.
        Assert.False(adapter.CanGroup([Item(alpha)], Item(beta))); Assert.False(adapter.Group([Item(alpha)], Item(beta)));
        // Two on their own make a new group, a favorite too, and one step takes it back.
        Assert.True(adapter.CanGroup([Item(delta)], Item(gamma))); Assert.True(adapter.Group([Item(delta)], Item(gamma)));
        Assert.Equal(2, library.Groups.Count); Assert.Equal(Item(delta).Document.GroupId, Item(gamma).Document.GroupId); Assert.EndsWith(": Delta,Gamma", Now());
        Assert.True(library.Undo()); Assert.Equal("Biology: Alpha,Beta", Now()); Assert.Null(Item(gamma).Document.GroupId); Assert.Null(Item(delta).Document.GroupId);
        // Onto one in a group: into that group. Several at once as well.
        Assert.True(adapter.Group([Item(gamma), Item(delta)], Item(beta))); Assert.Equal("Biology: Alpha,Beta,Delta,Gamma", Now());
        Assert.True(library.Undo()); Assert.Equal("Biology: Alpha,Beta", Now());
        // Out of a group of two onto one on its own: a new group, and nobody is left in a group alone.
        Assert.True(adapter.Group([Item(alpha)], Item(delta))); Assert.EndsWith(": Alpha,Delta", Now()); Assert.Single(library.Groups); Assert.Null(Item(beta).Document.GroupId);
        Assert.True(library.Undo()); Assert.Equal("Biology: Alpha,Beta", Now());
        // With groups hidden the two would vanish.
        library.IsGroupsVisible = false; Assert.False(adapter.CanGroup([Item(delta)], Item(gamma)));
    });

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
        void Save() { switch (kind) { case EditorDocumentKind.Flashcards: vm.FlashcardSets.TrySave(); break; case EditorDocumentKind.Quiz: vm.Quizzes.TrySave(); break; default: vm.MindMaps.TrySave(); break; } }
        Save(); Assert.Equal(0, heard);

        // The notes have nothing to do with it.
        vm.Notes.AddNew(); Assert.Equal(0, heard);

        Add(vm, kind, "Epsilon"); Assert.True(heard > 0); tree.Refresh();
        Assert.Contains("Epsilon", Shape(tree)); heard = 0;

        switch (vm.LibraryOf(kind)!.Find(delta))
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
        vm.FlashcardSets.SortKey = vm.Quizzes.SortKey = vm.MindMaps.SortKey = "title-desc";
        tree.Refresh(); Assert.Contains("#Biology | Beta | Alpha", Shape(tree));
    });

    [Fact] public void A_search_on_the_dashboard_hides_nothing_from_the_panel() => PageActionsTests.Run((vm, _) =>
    {
        var (tree, _, _, _, _) = Build(vm, EditorDocumentKind.Flashcards); var before = Shape(tree);
        vm.FlashcardSets.SearchQuery = "Delta"; Until(() => vm.FlashcardSets.Groups.Count == 0);
        tree.Detach(); tree.Attach(); Assert.Equal(before, Shape(tree));

        var a = vm.Notes.AddNew(); var b = vm.Notes.AddNew(); var c = vm.Notes.AddNew();
        foreach (var (page, title) in new[] { (a, "Cells"), (b, "Genetics"), (c, "Journal") }) vm.Notes.RenameItem(page.Document.Id, title);
        DashboardGroups.Make(vm, DashboardMotionScope.Notes, a.Document.Id, b.Document.Id);
        var pages = new PageTreeModel(vm.Notes); pages.Attach(); Assert.Contains("Cells", Shape(pages));
        var id = a.Document.GroupId!.Value;
        vm.Notes.SearchQuery = "Journal"; Until(() => vm.Notes.Groups.Count == 0);
        vm.Notes.Save(); pages.Detach(); pages.Attach(); pages.Refresh(); Assert.Contains("Cells", Shape(pages)); Assert.Contains("Genetics", Shape(pages));
        // Its header's menu still acts on it.
        Assert.True(vm.Notes.RenameGroup(vm.Notes.GroupOf(id)!, "Biology")); pages.Refresh(); Assert.Contains("#Biology", Shape(pages));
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
        var again = new PageTreeModel(vm.LibraryOf(EditorDocumentKind.Flashcards)); again.Attach(); Assert.Equal(Shape(cards), Shape(again));

        // A settings file that names no such kind opens on the notes.
        saved.PagesPanelKind = "Poster"; AppSettingsService.Save(saved);
        Assert.Equal(EditorDocumentKind.Note, new MainViewModel(saved, false, false).PagesPanelKind);
    });

    [Fact] public void An_empty_library_says_so_and_one_not_read_yet_is_loading() => PageActionsTests.Run((vm, _) =>
    {
        var source = vm.LibraryOf(EditorDocumentKind.Quiz);
        Assert.Equal(TreeSourceState.Loading, source.State);
        Build(vm, EditorDocumentKind.Flashcards); Assert.Equal(TreeSourceState.Loading, source.State);
        vm.Ready(EditorDocumentKind.Quiz);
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
        var library = vm.LibraryOf(kind)!; library.DisbandGroup(library.Groups[0], delete);
    }

    private static List<Guid> Ids(MainViewModel vm, EditorDocumentKind kind, bool trash)
        => vm.Cards(kind, trash).Select(item => ((ILibraryItem)item).Document.Id).ToList();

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
        foreach (var library in vm.Libraries) LibraryKit.ForgetSteps(library);
    }

    private static string Titles(MainViewModel vm, EditorDocumentKind kind, bool trash = false)
        => string.Join(",", vm.Cards(kind, trash).Select(item => ((Scriblucent.Library.ILibraryItem)item).Title).Order(StringComparer.Ordinal));

    /// <summary>What the dashboard shows of its groups.</summary>
    private static string Dashboard(MainViewModel vm, EditorDocumentKind kind) => string.Join(" | ",
        vm.LibraryOf(kind)!.Groups.Select(g => $"{g.Name}: {string.Join(",", g.Items.Select(s => s.Title))}"));

    private static string Saved(MainViewModel vm, string folder, EditorDocumentKind kind) => !vm.FinishSaving(TimeSpan.FromSeconds(10)) ? "" : File.ReadAllText(Directory.GetFiles(Path.Combine(folder, "library"), kind switch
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
            var colours = string.Join(",", vm.LibraryOf(kind).PageGroups().Select(g => g.Color));
            return $"{Shape(tree)} ## {Dashboard(vm, kind)} ## {colours} ## {Titles(vm, kind, trash: true)}";
        }
        var before = State(); var notes = vm.Notes.Items.Count;

        switch (edit)
        {
            case "rename": Assert.True(vm.LibraryOf(kind)!.RenameItem(alpha, "  Omega ")); break;
            case "favorite": Assert.True(vm.LibraryOf(kind)!.SetFavorite(delta, true)); break;
            case "unfavorite": Assert.True(vm.LibraryOf(kind)!.SetFavorite(gamma, false)); break;
            case "favorites": Assert.True(vm.LibraryOf(kind)!.SetFavorites([delta, gamma, alpha], true)); break;
            case "out of group": Assert.True(vm.LibraryOf(kind)!.MoveItems([alpha], null)); break;
            case "into group": Assert.True(vm.LibraryOf(kind)!.MoveItems([gamma, delta], group)); break;
            case "reorder": Assert.True(tree.ApplyDrop(tree.ResolveDrop(tree.Rows.IndexOf(Row(tree, "Alpha")), .2, [delta], false), [delta])); break;
            case "drop on favorites": Assert.True(tree.ApplyDrop(tree.ResolveDrop(1, .9, [alpha, delta], false), [alpha, delta])); break;
            case "duplicate": Assert.True(vm.LibraryOf(kind)!.DuplicateItems([alpha])); break;
            case "duplicate several": Assert.True(vm.LibraryOf(kind)!.DuplicateItems([alpha, delta])); break;
            case "trash": Assert.True(vm.LibraryOf(kind)!.TrashItems([beta])); break;
            case "trash several": Assert.True(vm.LibraryOf(kind)!.TrashItems([alpha, gamma])); break;
            case "group name": vm.LibraryOf(kind).RenameGroup(vm.LibraryOf(kind).GroupOf(group)!, "Cells"); break;
            case "group colour": vm.LibraryOf(kind).ColorGroup(vm.LibraryOf(kind).GroupOf(group)!, "#ECFDF3"); break;
            case "disband": vm.LibraryOf(kind).DisbandGroup(vm.LibraryOf(kind).GroupOf(group)!, deleteItems: false); break;
            default: vm.LibraryOf(kind).DisbandGroup(vm.LibraryOf(kind).GroupOf(group)!, deleteItems: true); break;
        }
        var after = State(); Assert.NotEqual(before, after);
        // One step, whatever it took; the notes have none of it.
        for (var round = 0; round < 2; round++)
        {
            var saved = Saved(vm, folder, kind);
            Assert.True(vm.LibraryOf(kind).Undo());
            var undone = State();
            // A copy undone waits in the trash, where redo finds it.
            if (edit.StartsWith("duplicate")) { Assert.Equal(before[..before.LastIndexOf("## ")], undone[..undone.LastIndexOf("## ")]); Assert.NotEqual("", Titles(vm, kind, trash: true)); }
            else Assert.Equal(before, undone);
            Assert.NotEqual(saved, Saved(vm, folder, kind));
            Assert.False(vm.LibraryOf(kind).Undo());
            Assert.True(vm.LibraryOf(kind).Redo()); Assert.Equal(after, State()); Assert.False(vm.LibraryOf(kind).Redo());
        }
        Assert.Equal(notes, vm.Notes.Items.Count);
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Undo_in_one_list_never_reaches_another(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var other = kind == EditorDocumentKind.Quiz ? EditorDocumentKind.MindMap : EditorDocumentKind.Quiz;
        var (_, alpha, _, _, _) = Build(vm, kind); var (_, elsewhere, _, _, _) = Build(vm, other); Settled(vm);
        vm.LibraryOf(kind)!.RenameItem(alpha, "Omega"); vm.LibraryOf(other)!.RenameItem(elsewhere, "Sigma");
        var note = vm.Notes.AddNew(); vm.Notes.RenameItem(note.Document.Id, "Cells");

        Assert.True(vm.LibraryOf(kind).Undo()); Assert.False(vm.LibraryOf(kind).Undo());
        Assert.Contains("Alpha", Titles(vm, kind)); Assert.Contains("Sigma", Titles(vm, other)); Assert.Equal("Cells", note.Title);
        Assert.True(vm.LibraryOf(EditorDocumentKind.Note).Undo()); Assert.NotEqual("Cells", note.Title); Assert.Contains("Sigma", Titles(vm, other));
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
            Assert.True(vm.LibraryOf(kind).Undo(), "Nothing to undo"); Assert.Equal(start, State());
            Assert.True(vm.LibraryOf(kind).Redo()); Assert.Equal(changed, State()); Assert.True(vm.LibraryOf(kind).Undo()); Assert.Equal(start, State());
        }
        object Item(Guid id) => vm.LibraryOf(kind)!.Find(id)!;
        Undoes(() => { switch (Item(delta)) { case FlashcardSetViewModel s: vm.FlashcardSets.TogglePin(s); break; case QuizViewModel q: vm.Quizzes.TogglePin(q); break; case MindMapViewModel m: vm.MindMaps.TogglePin(m); break; } });
        Undoes(() => Assert.True(vm.LibraryOf(kind).MoveToGroup([(ILibraryItem)Item(alpha)], null)));
        Undoes(() => { switch (Item(delta)) { case FlashcardSetViewModel s: vm.FlashcardSets.RequestDelete(s); break; case QuizViewModel q: vm.Quizzes.RequestDelete(q); break; case MindMapViewModel m: vm.MindMaps.RequestDelete(m); break; } });
        Undoes(() => Assert.True(vm.LibraryOf(kind).Rename([new RenameChange(beta, "Beta", "Better")])));
        Undoes(() => Assert.True(vm.TryReorderDashboard([Item(beta)], Item(alpha), after: false)));
        // Chosen there.
        void Chosen(Action<MainViewModel> act, params Guid[] ids)
        { vm.DashboardSelection.Begin(ids[0]); foreach (var id in ids.Skip(1)) vm.DashboardSelection.Toggle(id); act(vm); if (vm.IsMassSelectMode) vm.DashboardSelection.End(); }
        Undoes(() => Chosen(v => v.DeleteSelectedNotesCommand.Execute(null), alpha, gamma));
        Undoes(() => Chosen(v => v.GroupSelectedNotesCommand.Execute(null), gamma, delta));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Grouping_is_no_edit_so_the_dates_stay(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, beta, gamma, delta) = Build(vm, kind); Settled(vm); var library = vm.LibraryOf(kind)!;
        ILibraryItem Item(Guid id) => (ILibraryItem)library.Find(id)!;
        string Dates() => string.Join(" ", new[] { alpha, beta, gamma, delta }.Select(id => Item(id).Document.LastModified.Ticks));
        string Groups() => string.Join(" ", new[] { alpha, beta, gamma, delta }.Select(id => Item(id).Document.GroupId));
        var dates = Dates();
        void Moves(Action change) { var before = Groups(); change(); Assert.NotEqual(before, Groups()); Assert.Equal(dates, Dates()); }
        void Chosen(Action act, params Guid[] ids)
        { vm.DashboardSelection.Begin(ids[0]); foreach (var id in ids.Skip(1)) vm.DashboardSelection.Toggle(id); act(); if (vm.IsMassSelectMode) vm.DashboardSelection.End(); }
        Moves(() => Chosen(library.GroupSelected, gamma, delta));
        Moves(() => Chosen(library.UngroupSelected, gamma, delta));
        Moves(() => Assert.True(library.GroupWith([Item(delta)], Item(alpha))));
        Moves(() => Assert.True(library.MoveToGroup([Item(delta)], null)));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void A_change_that_cannot_be_saved_is_not_made(string name) => PageActionsTests.Run((vm, folder) =>
    {
        var kind = Kind(name); var (tree, alpha, _, _, delta) = Build(vm, kind); vm.LibraryOf(kind)!.RenameItem(delta, "Dune");
        Settled(vm); Assert.True(vm.LibraryOf(kind)!.RenameItem(delta, "Delta")); Assert.True(vm.FinishSaving(TimeSpan.FromSeconds(10))); tree.Refresh(); var before = Shape(tree);
        var path = Directory.GetFiles(Path.Combine(folder, "library"), "*.json", SearchOption.AllDirectories).Single(p => File.ReadAllText(p).Contains("Biology"));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            void Fails(Action act) { act(); Assert.True(vm.FinishSaving(TimeSpan.FromSeconds(10))); tree.Refresh(); Assert.Equal(before, Shape(tree)); Assert.Equal("", Titles(vm, kind, trash: true)); }
            Fails(() => vm.LibraryOf(kind)!.RenameItem(alpha, "Omega"));
            Fails(() => vm.LibraryOf(kind)!.TrashItems([alpha]));
            Fails(() => vm.LibraryOf(kind)!.MoveItems([delta], null, alpha));
            Fails(() => Assert.True(vm.LibraryOf(kind).Undo()));
            Fails(() => { vm.LibraryOf(kind)!.RenameItem(alpha, "Once"); vm.LibraryOf(kind)!.RenameItem(alpha, "Twice"); });
        }
        // The step was kept, and works once the file can be written.
        Assert.True(vm.LibraryOf(kind).Undo()); tree.Refresh(); Assert.Contains("Dune", Shape(tree));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void An_open_document_is_asked_about_before_it_leaves(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, _, _, _) = Build(vm, kind); Settled(vm);
        Assert.True(vm.LibraryOf(kind)!.DuplicateItems([alpha]));
        vm.EditorRemovalGuard = _ => false;
        Assert.False(vm.LibraryOf(kind)!.TrashItems([alpha])); Assert.Equal("", Titles(vm, kind, trash: true));
        Assert.False(vm.LibraryOf(kind).Undo()); Assert.Equal("", Titles(vm, kind, trash: true));
        vm.EditorRemovalGuard = _ => true;
        Assert.True(vm.LibraryOf(kind).Undo()); Assert.NotEqual("", Titles(vm, kind, trash: true));
    });

    /// <summary>What was done to a document since (its editor saved it) is kept when an older step is undone.</summary>
    [Fact] public void Undo_keeps_what_was_written_since() => PageActionsTests.Run((vm, _) =>
    {
        var (_, alpha, _, _, _) = Build(vm, EditorDocumentKind.Quiz); Settled(vm);
        vm.LibraryOf(EditorDocumentKind.Quiz)!.SetFavorite(alpha, true);
        var quiz = EditorHosting.Clone(((QuizViewModel)vm.LibraryOf(EditorDocumentKind.Quiz)!.Find(alpha)!).Document);
        quiz.Title = "Typed in its editor"; quiz.PassingScorePercent = 73; quiz.ShowAnswers = true; Assert.True(vm.Quizzes.CommitFromEditor(quiz));
        Assert.True(vm.LibraryOf(EditorDocumentKind.Quiz).Undo());
        var now = ((QuizViewModel)vm.LibraryOf(EditorDocumentKind.Quiz)!.Find(alpha)!).Document;
        Assert.False(now.IsPinned); Assert.Equal("Typed in its editor", now.Title); Assert.Equal(73, now.PassingScorePercent); Assert.True(now.ShowAnswers);
    });

    [Fact] public void Undo_drops_a_step_whose_document_was_deleted_for_good() => PageActionsTests.Run((vm, _) =>
    {
        var (_, alpha, _, _, _) = Build(vm, EditorDocumentKind.MindMap); Settled(vm);
        Assert.True(vm.LibraryOf(EditorDocumentKind.MindMap)!.TrashItems([alpha])); vm.MindMaps.Trash.Clear();
        Assert.False(vm.LibraryOf(EditorDocumentKind.MindMap).Undo()); Assert.Equal("Beta,Delta,Gamma", Titles(vm, EditorDocumentKind.MindMap));
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Items_gone_to_the_trash_are_told_once_and_can_be_undone(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, beta, _, delta) = Build(vm, kind); Settled(vm); var library = vm.LibraryOf(kind)!;
        var told = new List<TrashedStep>(); vm.MovedToTrash += told.Add;
        Assert.True(library.TrashItems([delta])); Assert.Equal("Delta", Assert.Single(told).What);
        Assert.True(library.TrashItems([alpha, beta])); Assert.Equal(2, told.Count); Assert.StartsWith("2 ", told[1].What);
        Assert.False(told[0].CanUndo); Assert.True(told[1].CanUndo);
        Assert.True(told[1].History.Undo()); Assert.NotNull(library.Find(alpha)); Assert.NotNull(library.Find(beta)); Assert.Null(library.Find(delta));
        Assert.False(told[1].CanUndo); Assert.Equal(2, told.Count);
        // A copy made is no news from the trash, nor is a name.
        Assert.True(library.DuplicateItems([alpha])); Assert.Equal(2, told.Count);
    });

    [Fact]
    public void Every_document_of_every_kind_can_be_gone_to() => PageActionsTests.Run((vm, _) =>
    {
        var note = vm.Notes.AddNew(); Assert.True(vm.Notes.RenameItem(note.Document.Id, "Alpha note"));
        var now = DateTime.UtcNow; var ids = new Dictionary<EditorDocumentKind, Guid>();
        foreach (var kind in new[] { "Flashcards", "Quiz", "MindMap" }.Select(Kind))
        {
            var id = ids[kind] = Add(vm, kind, "Alpha " + kind);
            vm.LibraryOf(kind)!.Find(id)!.Document.LastModified = now.AddMinutes((int)kind);
        }
        var gone = Add(vm, EditorDocumentKind.Quiz, "Alpha gone"); Assert.True(vm.LibraryOf(EditorDocumentKind.Quiz)!.TrashItems([gone]));
        var all = PageMoveDestinations.Documents(vm);
        Assert.Equal(4, all.Count); Assert.All(all, place => Assert.NotNull(place.Parent));
        // The one changed last first, each with its kind; what is in the trash is not there.
        Assert.Equal(ids.OrderByDescending(pair => (int)pair.Key).Select(pair => pair.Value), all.Where(place => place.Kind != EditorDocumentKind.Note).Select(place => place.Parent!.Value));
        Assert.Equal(4, PageMoveDestinations.Search(all, "alpha").Count);
        Assert.Equal(note.Document.Id, Assert.Single(PageMoveDestinations.Search(all, "alpha note")).Parent);
    });

    [Theory] [MemberData(nameof(Kinds))]
    public void Move_to_offers_the_other_groups_only(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var (_, alpha, beta, gamma, delta) = Build(vm, kind); var source = vm.LibraryOf(kind);
        string To(params Guid[] ids) => string.Join(",", PageMoveDestinations.Groups(source, ids).Select(p => p.Title));
        Assert.Equal("Ungrouped", To(alpha)); Assert.Equal("Ungrouped", To(alpha, beta)); Assert.Equal("Biology", To(delta)); Assert.Equal("Biology,Ungrouped", To(alpha, gamma));
        Assert.Equal("Biology", PageMoveDestinations.Search(PageMoveDestinations.Groups(source, [delta]), "bio").Single().Title);
        vm.LibraryOf(kind).DisbandGroup(vm.LibraryOf(kind).GroupOf(PageMoveDestinations.Groups(source, [delta])[0].Group!.Value)!, deleteItems: false); Assert.Equal("", To(delta));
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
            var known = vm.FlashcardSets.Items.First(s => s.Document.Id == id).Document;
            vm.FlashcardSets.AddOrUpdate(new FlashcardSetDocument { Id = id, Title = known.Title, GroupId = known.GroupId, IsPinned = known.IsPinned, Cards = [.. cards] }); tree.Refresh();
        }
        string Due() => string.Join(" ", tree.Rows.Where(r => r.Due > 0).Select(r => $"{r.Title}:{r.Due}"));
        var told = 0; vm.FlashcardsDueChanged += (_, _) => told++;
        Assert.Equal("", Due()); Assert.Equal(0, vm.FlashcardsDue());

        // New, overdue and today's count; tomorrow's does not.
        Cards(alpha, Card(null), Card(-3), Card(0), Card(1)); Cards(beta, Card(0)); Cards(gamma, Card(2));
        Assert.Equal("Alpha:3 Beta:1", Due()); Assert.Equal(4, vm.FlashcardsDue()); Assert.True(told > 0);
        Assert.Equal(vm.FlashcardSets.Items.First(s => s.Document.Id == alpha).DueCount, Row(tree, "Alpha").Due);

        // Folded, the group says so for them; unfolded, they do.
        tree.ToggleExpanded(Row(tree, "Biology", PageRowKind.Group)); Assert.Equal("Biology:4", Due());
        tree.ToggleExpanded(Row(tree, "Biology", PageRowKind.Group)); Assert.Equal("Alpha:3 Beta:1", Due());
        tree.Search("alp"); Assert.Equal("Alpha:3", Due()); tree.Search("");

        // A favorite's shortcut too; folded, Favorites.
        Cards(gamma, Card(0)); Assert.Equal("Gamma:1 Alpha:3 Beta:1 Gamma:1", Due());
        tree.ToggleExpanded(tree.Rows[0]); Assert.StartsWith("Favorites:1 ", Due()); tree.ToggleExpanded(tree.Rows[0]);

        // Reviewed only (nothing else of the set changed), and looked at again: followed.
        var set = vm.FlashcardSets.Items.First(s => s.Document.Id == beta).Document; set.Cards[0].DueDate = DateTime.Now.AddDays(4);
        vm.CheckFlashcardsDue(); tree.Refresh(); Assert.Equal("Gamma:1 Alpha:3 Gamma:1", Due());

        // In the trash, nothing is waiting.
        Assert.True(vm.LibraryOf(EditorDocumentKind.Flashcards)!.TrashItems([alpha])); tree.Refresh();
        Assert.Equal("Gamma:1 Gamma:1", Due()); Assert.Equal(1, vm.FlashcardsDue());
        Assert.True(vm.LibraryOf(EditorDocumentKind.Flashcards).Undo()); tree.Refresh(); Assert.Equal(4, vm.FlashcardsDue());
    });

    [Fact]
    public void Nothing_else_is_ever_due() => PageActionsTests.Run((vm, _) =>
    {
        foreach (var kind in new[] { EditorDocumentKind.Quiz, EditorDocumentKind.MindMap })
        { var (tree, _, _, _, _) = Build(vm, kind); Assert.All(tree.Rows, row => Assert.Equal(0, row.Due)); }
        Assert.False(vm.LibraryOf(EditorDocumentKind.Note).CountsDue);
    });

    /// <summary>The list on the dashboard was made while it still had its group.</summary>
    [Theory] [InlineData("Note")] [InlineData("Flashcards")] [InlineData("Quiz")] [InlineData("MindMap")]
    public void One_left_alone_in_a_group_stands_by_itself_on_the_dashboard(string name) => PageActionsTests.Run((vm, _) =>
    {
        var kind = Kind(name); var group = Guid.NewGuid();
        var item = LibraryKit.Item(kind, "Alone", group); vm.Put(item);
        var library = vm.LibraryOf(kind)!; var view = (System.ComponentModel.ICollectionView)library.GetType().GetProperty("View")!.GetValue(library)!;
        Assert.Empty(view.Cast<object>());
        library.GetType().GetMethod("DropSmallGroups", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(library, null);
        Assert.Same(item, Assert.Single(view.Cast<object>()));
    });

    private sealed class MenuHost(bool dashboard) : Controls.IItemMenuHost
    {
        internal List<PageAction> Asked { get; } = [];
        internal int Changes { get; private set; }
        public System.Windows.Window? DialogOwner => null;
        public bool IsDashboard => dashboard;
        public bool RunOwn(PageAction action, ILibraryItem item, System.Windows.FrameworkElement target) { Asked.Add(action); return action is not (PageAction.Favorite or PageAction.Duplicate or PageAction.RemoveFromGroup); }
        public void Changed() => Changes++;
        public Task RunOperationAsync(Func<CancellationToken, IProgress<string>, Task> work) => Task.CompletedTask;
    }

    /// <summary>One menu for a card and its row in the panel, whichever kind: what it offers is the list's, and
    /// what a view does not do its own way is done to the document.</summary>
    [Theory] [InlineData("Note")] [MemberData(nameof(Kinds))]
    public void A_card_and_its_row_open_one_menu(string name) => PageActionsTests.Run((vm, _) =>
    {
        LocalizationService.SetCulture("en");
        var kind = name == "Note" ? EditorDocumentKind.Note : Kind(name); vm.Ready(kind); var library = vm.LibraryOf(kind);
        var group = Guid.NewGuid(); var one = vm.Put(LibraryKit.Item(kind, "One", group)); vm.Put(LibraryKit.Item(kind, "Two", group)); vm.Put(LibraryKit.Item(kind, "Three", group));
        one.Document.Schedules = [new() { ScheduledAt = DateTime.Now.AddDays(1) }];
        static string Read(System.Windows.Controls.ContextMenu menu) => string.Join(" ", menu.Items.Cast<object>().Select(item => item is System.Windows.Controls.MenuItem choice ? (string)choice.Header : "|"));
        static void Press(System.Windows.Controls.ContextMenu menu, string key)
        {
            menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => (string)item.Header == LocalizationService.GetString(key)).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }
        foreach (var dashboard in new[] { false, true })
        {
            var host = new MenuHost(dashboard); var target = new System.Windows.Controls.Border();
            System.Windows.Controls.ContextMenu Menu() => Controls.ItemActionMenu.Build(vm, host, library.Find(one.Document.Id)!, target);
            Assert.Equal(string.Join(" | ", PageActionCatalog.Menu(kind, grouped: true, dashboard).Select(actions => string.Join(" ", actions.Select(action => LocalizationService.GetString(PageActionCatalog.HeaderKey(action, false)))))), Read(Menu()));
            Press(Menu(), "AddToFavorites"); Assert.True(one.Document.IsPinned); Press(Menu(), "RemoveFromFavorites"); Assert.False(one.Document.IsPinned);
            Press(Menu(), "Delete"); Assert.Equal([PageAction.Favorite, PageAction.Favorite, PageAction.Delete], host.Asked); Assert.Equal(2, host.Changes);
        }
        var panel = new MenuHost(false);
        Press(Controls.ItemActionMenu.Build(vm, panel, one, new System.Windows.Controls.Border()), "Duplicate");
        var copy = library.Items.Single(item => item.Title.StartsWith("One") && item != one);
        Assert.Empty(copy.Document.Schedules); Assert.Single(one.Document.Schedules); // a copy never reminds of the same again
        Press(Controls.ItemActionMenu.Build(vm, panel, one, new System.Windows.Controls.Border()), "RemoveFromGroup"); Assert.Null(library.Find(one.Document.Id)!.Document.GroupId);
        // Several chosen: the same for every kind, and only what can change something is offered.
        var chosen = Controls.ItemActionMenu.BuildSelection(vm, panel, kind, [one.Document.Id]);
        Assert.Equal(string.Join(" | ", PageActionCatalog.SelectionMenu().Select(actions => string.Join(" ", actions.Select(action => LocalizationService.GetString(PageActionCatalog.HeaderKey(action)))))), Read(chosen));
        Assert.Equal(["MassSelectUnpinSelected"], chosen.Items.OfType<System.Windows.Controls.MenuItem>().Where(item => !item.IsEnabled).Select(item => (string)item.Header == LocalizationService.GetString("MassSelectUnpinSelected") ? "MassSelectUnpinSelected" : (string)item.Header));
        Assert.DoesNotContain("<MenuItem", File.ReadAllText(Path.Combine(Root(), "Scriblucent", "Views", "Dashboards", "DashboardPage.xaml")));
    });

    /// <summary>The page asks for its words and its look by name: each kind has them all, in both languages.</summary>
    [Theory] [MemberData(nameof(Kinds))]
    public void Every_kind_has_the_words_and_the_look_the_page_asks_for(string name)
    {
        var kind = Kind(name); var folder = Path.Combine(Root(), "Scriblucent", "Views", "Dashboards");
        var page = File.ReadAllText(Path.Combine(folder, "DashboardPage.xaml")); var look = File.ReadAllText(Path.Combine(folder, "Looks", kind.Dashboard() + ".xaml"));
        string[] Asked(string group) => [.. Regex.Matches(page, $@"\{{StaticResource {group}\.(\w+)\}}").Select(m => m.Groups[1].Value).Distinct().Order()];
        Assert.Equal(Asked("Words"), kind.Words().All.Select(word => word.Name).Order());
        Assert.Equal(Asked("Look").Except(["Icon", "Scope"]), Regex.Matches(look, @"x:Key=""Look\.(\w+)""").Select(m => m.Groups[1].Value).Order());
        var strings = new System.Resources.ResourceManager("Scriblucent.Resources.Strings", typeof(MainViewModel).Assembly);
        foreach (var (_, key) in kind.Words().All)
            foreach (var culture in new[] { "en", "lt" }) Assert.False(string.IsNullOrWhiteSpace(strings.GetString(key, System.Globalization.CultureInfo.GetCultureInfo(culture))), key + " in " + culture);
    }

    private static string Root()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Scriblucent", "Scriblucent.csproj"))) folder = Path.GetDirectoryName(folder)!;
        return folder;
    }
}
