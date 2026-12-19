using System.Collections.Specialized;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>The pages tree's rules, apart from the screen: what is listed and how, what changes
/// when, keyboard targets, choosing, and every row of the drop table.</summary>
public class PageTreeModelTests
{
    /// <summary>A small library the tree reads, with what the tree asked of it.</summary>
    private sealed class Library : IPageTreeSource
    {
        public readonly List<NoteDocument> Pages = [];
        public readonly List<PageTreeGroup> Groups = [];
        public readonly List<Guid> FavoriteOrder = [];
        public readonly List<string> Calls = [];
        public int HierarchyReads;
        public long Version { get; private set; } = 1;
        public event EventHandler<PageTreeChangedEventArgs>? PageTreeChanged;
        long IPageTreeSource.PageTreeVersion => Version;
        public NoteHierarchy PageHierarchy(bool trash = false) { HierarchyReads++; return new NoteHierarchy(Pages); }
        public Comparison<NoteDocument> PageSiblingOrder() => (a, b) => string.CompareOrdinal(a.Title, b.Title);
        public IReadOnlyList<PageTreeGroup> PageGroups() => [.. Groups, new PageTreeGroup(null, "Ungrouped", null)];
        public IReadOnlyList<NoteDocument> FavoritePages() => Pages.Where(p => p.IsPinned).OrderBy(p => FavoriteOrder.IndexOf(p.Id) is var i and >= 0 ? i : int.MaxValue).ToList();
        public HashSet<Guid> ExpandedNotePages { get; } = [];
        public HashSet<Guid> FoldedPageGroups { get; } = [];
        public bool FavoritesFolded { get; set; }
        public int Saves;
        public void SavePagePreferences() => Saves++;
        public bool MovePage(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null)
        {
            Calls.Add($"move {Title(id)} to {(parent is Guid p ? Title(p) : "top")} group {group?.ToString()[..4] ?? "none"} anchor {(anchor is Guid a ? Title(a) : "none")} {(after ? "after" : "before")} selection {selection?.Count ?? 0}");
            return true;
        }
        public bool SetFavorite(Guid id, bool favorite, Guid? anchor = null, bool after = false)
        {
            Calls.Add($"{(favorite ? "favorite" : "unfavorite")} {Title(id)} anchor {(anchor is Guid a ? Title(a) : "none")} {(after ? "after" : "before")}");
            return true;
        }
        public void AsOneStep(Action change) => change();
        public string Title(Guid id) => Pages.First(p => p.Id == id).Title;
        public void Changed(params Guid[] pages) { Version++; PageTreeChanged?.Invoke(this, new PageTreeChangedEventArgs(Version, pages.Length == 0 ? null : pages)); }
        public NoteDocument Add(string title, NoteDocument? parent = null, Guid? group = null, bool pinned = false)
        {
            var page = new NoteDocument { Title = title, ParentNoteId = parent?.Id, GroupId = parent?.GroupId ?? group, IsPinned = pinned };
            Pages.Add(page); return page;
        }
    }

    private static readonly Guid Biology = Guid.NewGuid(), Exams = Guid.NewGuid();

    /// <summary>Biology: Cells (Membranes, Organelles (Ribosomes)), Genetics. Exams: Plan. Ungrouped: Ideas.</summary>
    private static (Library Library, PageTreeModel Tree, Dictionary<string, NoteDocument> Page) Build()
    {
        var library = new Library();
        library.Groups.Add(new PageTreeGroup(Biology, "Biology", "#FF336699"));
        library.Groups.Add(new PageTreeGroup(Exams, "Exams", null));
        var cells = library.Add("Cells", group: Biology);
        var membranes = library.Add("Membranes", cells);
        var organelles = library.Add("Organelles", cells);
        var ribosomes = library.Add("Ribosomes", organelles);
        var genetics = library.Add("Genetics", group: Biology);
        var plan = library.Add("Plan", group: Exams);
        var ideas = library.Add("Ideas");
        var tree = new PageTreeModel(library);
        var pages = library.Pages.ToDictionary(p => p.Title);
        return (library, tree, pages);
    }

    private static string Shape(PageTreeModel tree) => string.Join(" | ", tree.Rows.Select(r => r.Kind switch
    {
        PageRowKind.FavoritesHeader => "*" + r.Title,
        PageRowKind.Favorite => "*" + r.Title,
        PageRowKind.Group => (r.SeparatorBefore ? "— " : "") + "#" + r.Title + (r.Expanded ? "" : $"({r.FoldedCount})"),
        PageRowKind.Empty => new string('.', r.Depth) + "(empty)",
        _ => new string('.', r.Depth) + r.Title + (r.ChildCount > 0 && !r.Expanded ? $"({r.FoldedCount})" : ""),
    }));

    private static PageRow Row(PageTreeModel tree, string title, PageRowKind kind = PageRowKind.Page) => tree.Rows.First(r => r.Kind == kind && r.Title == title);
    private static int At(PageTreeModel tree, string title, PageRowKind kind = PageRowKind.Page) => tree.Rows.IndexOf(Row(tree, title, kind));

    [Fact] public void Lists_sections_in_order_with_folded_counts_and_lines_between()
    {
        var (_, tree, _) = Build();
        tree.Attach();
        Assert.Equal("#Biology | Cells(2) | Genetics | — #Exams | Plan | — #Ungrouped | Ideas", Shape(tree));
    }

    [Fact] public void A_page_just_made_is_revealed_before_the_library_says_it_changed()
    {
        var (library, tree, _) = Build();
        tree.Attach();
        var made = library.Add("Made", library.Pages.First(p => p.Title == "Cells"));
        Assert.Equal("Made", tree.Reveal(made.Id)?.Title);
        Assert.Null(tree.Reveal(Guid.NewGuid()));
    }

    [Fact] public void Ten_thousand_pages_are_listed_unfolded_and_searched_without_a_wait()
    {
        var library = new Library();
        var groups = Enumerable.Range(0, 20).Select(i => Guid.NewGuid()).ToArray();
        for (var i = 0; i < groups.Length; i++) library.Groups.Add(new PageTreeGroup(groups[i], "Group " + i, null));
        // One page of 500 subpages, then branches six deep; a hundred favorites.
        var wide = library.Add("Wide", group: groups[0]);
        for (var i = 0; i < 500; i++) library.Add($"Wide {i:000}", wide);
        for (var i = 0; library.Pages.Count < 10_000; i++)
        {
            NoteDocument? parent = null;
            for (var depth = 0; depth < 6 && library.Pages.Count < 10_000; depth++) parent = library.Add($"Page {i:0000} level {depth}", parent, groups[i % 20], pinned: depth == 0 && i < 100);
        }
        var tree = new PageTreeModel(library);
        static double Ms(Action work) { var clock = System.Diagnostics.Stopwatch.StartNew(); work(); return clock.Elapsed.TotalMilliseconds; }
        var fill = Ms(tree.Attach);
        var row = Row(tree, "Wide"); var before = tree.Rows.Count;
        var unfold = Ms(() => tree.SetExpanded(row, true));
        Assert.Equal(before + 500, tree.Rows.Count);
        var fold = Ms(() => tree.SetExpanded(row, false));
        Assert.Equal(before, tree.Rows.Count);
        var search = Ms(() => tree.Search("level 5"));
        Assert.Contains(tree.Rows, r => r.Title.EndsWith("level 5"));
        // Many times what they take, so only a change in kind fails here (a list read again per row).
        Assert.True(fill < 1500 && unfold < 500 && fold < 500 && search < 1000, $"fill {fill:F0} ms, unfold {unfold:F0} ms, fold {fold:F0} ms, search {search:F0} ms");
    }

    [Fact] public void Unfolding_lists_the_subpages_and_an_unfolded_page_without_any_says_so()
    {
        var (library, tree, page) = Build();
        tree.Attach();
        tree.SetExpanded(Row(tree, "Cells"), true);
        tree.SetExpanded(Row(tree, "Membranes"), true);
        Assert.Equal("#Biology | Cells | .Membranes | ..(empty) | .Organelles(1) | Genetics | — #Exams | Plan | — #Ungrouped | Ideas", Shape(tree));
        Assert.Equal(2, library.Saves);
        Assert.Contains(page["Cells"].Id, library.ExpandedNotePages);
    }

    [Fact] public void Folding_and_unfolding_change_the_list_by_exactly_the_rows_that_come_and_go()
    {
        var (_, tree, _) = Build();
        tree.Attach();
        var kept = tree.Rows.ToList();
        var events = new List<NotifyCollectionChangedEventArgs>();
        tree.Rows.CollectionChanged += (_, e) => events.Add(e);
        tree.SetExpanded(Row(tree, "Cells"), true);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(NotifyCollectionChangedAction.Add, e.Action));
        Assert.All(kept, row => Assert.Contains(row, tree.Rows));
        events.Clear();
        tree.SetExpanded(Row(tree, "Cells"), false);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(NotifyCollectionChangedAction.Remove, e.Action));
    }

    [Fact] public void Within_the_drawn_rows_a_change_is_told_as_rows_replaced_in_place()
    {
        var (library, tree, _) = Build();
        tree.Attach();
        tree.Drawn = () => (0, 3);
        var events = new List<NotifyCollectionChangedEventArgs>();
        tree.Rows.CollectionChanged += (_, e) => events.Add(e);
        foreach (var expanded in new[] { true, false })
        {
            events.Clear();
            var before = tree.Rows.Count;
            tree.SetExpanded(Row(tree, "Cells"), expanded);
            var plain = new PageTreeModel(library); plain.Attach();
            Assert.Equal(Shape(plain), Shape(tree));
            Assert.Equal(tree.Rows.Count, tree.Rows.Distinct().Count());
            Assert.Contains(events, e => e.Action == NotifyCollectionChangedAction.Replace);
            // Rows leave and arrive only past the drawn ones and the list's reserve of 8.
            var past = Math.Min(3 + 8, Math.Min(before, tree.Rows.Count));
            Assert.All(events.Where(e => e.Action != NotifyCollectionChangedAction.Replace),
                e => Assert.True(Math.Max(e.NewStartingIndex, e.OldStartingIndex) >= past, $"{e.Action} at {Math.Max(e.NewStartingIndex, e.OldStartingIndex)}"));
        }
    }

    [Fact] public void A_row_tells_only_of_what_changed_on_it()
    {
        var (library, tree, page) = Build();
        tree.Attach();
        var row = Row(tree, "Genetics");
        var told = new List<string?>();
        row.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        page["Genetics"].Title = "Heredity"; library.Changed();
        tree.Refresh();
        Assert.Same(row, Row(tree, "Heredity"));
        Assert.Equal(["Title"], told);
    }

    [Fact] public void Closed_it_hears_nothing_and_opened_it_reads_the_library_once()
    {
        var (library, tree, page) = Build();
        var invalidated = 0;
        tree.Invalidated += () => invalidated++;
        tree.Attach(); tree.Detach();
        var reads = library.HierarchyReads;
        page["Plan"].Title = "Revision plan"; library.Changed();
        Assert.Equal(0, invalidated); Assert.Equal(reads, library.HierarchyReads);
        tree.Attach();
        Assert.Equal(reads + 1, library.HierarchyReads);
        Assert.Contains(tree.Rows, r => r.Title == "Revision plan");
    }

    [Fact] public void A_page_saved_alone_moves_among_its_siblings_without_reading_the_library_again()
    {
        var (library, tree, page) = Build();
        tree.Attach();
        var reads = library.HierarchyReads;
        page["Cells"].Title = "Zoology"; library.Changed(page["Cells"].Id);
        tree.Refresh();
        Assert.Equal(reads, library.HierarchyReads);
        Assert.Equal("#Biology | Genetics | Zoology(2) | — #Exams | Plan | — #Ungrouped | Ideas", Shape(tree));
    }

    [Fact] public void Search_lists_matches_with_their_ancestors_unfolded_and_restores_the_folds_after()
    {
        var (library, tree, page) = Build();
        page["Plan"].IsPinned = true; library.Changed();
        tree.Attach();
        Assert.StartsWith("*Favorites", Shape(tree));
        tree.Search("ribo");
        Assert.Equal("#Biology | Cells | .Organelles | ..Ribosomes", Shape(tree));
        tree.Search("ribos");
        Assert.Equal("#Biology | Cells | .Organelles | ..Ribosomes", Shape(tree));
        tree.Search("");
        Assert.Equal("*Favorites | *Plan | — #Biology | Cells(2) | Genetics | — #Exams | Plan | — #Ungrouped | Ideas", Shape(tree));
        Assert.DoesNotContain(page["Cells"].Id, library.ExpandedNotePages);
    }

    [Fact] public void A_title_typed_in_an_open_tab_shows_on_its_rows_until_the_tab_closes()
    {
        var (library, tree, page) = Build();
        page["Genetics"].IsPinned = true; library.Changed();
        tree.Attach();
        tree.SetLiveTitle(page["Genetics"].Id, "Heredity");
        Assert.Equal("Heredity", Row(tree, "Heredity").Title);
        // A rename starts from it, not from the saved title.
        Assert.Equal("Heredity", tree.LiveTitleOf(page["Genetics"].Id));
        Assert.Equal("Heredity", Row(tree, "Heredity", PageRowKind.Favorite).Title);
        // Rows rebuilt (a fold, a change in the library) keep it.
        library.Changed(); tree.Refresh();
        Assert.Contains(tree.Rows, r => r.Kind == PageRowKind.Page && r.Title == "Heredity");
        tree.SetLiveTitle(page["Genetics"].Id, null);
        Assert.Contains(tree.Rows, r => r.Kind == PageRowKind.Page && r.Title == "Genetics");
        Assert.DoesNotContain(tree.Rows, r => r.Title == "Heredity");
        Assert.Null(tree.LiveTitleOf(page["Genetics"].Id));
    }

    [Fact] public void A_large_change_is_told_as_one_reset_and_small_ones_row_by_row()
    {
        var library = new Library();
        var big = library.Add("Big");
        for (var i = 0; i < PageTreeModel.LargeChange + 20; i++) library.Add($"Child {i:D3}", big);
        library.Add("Tail");
        var tree = new PageTreeModel(library);
        tree.Attach();
        var events = new List<NotifyCollectionChangedAction>();
        tree.Rows.CollectionChanged += (_, e) => events.Add(e.Action);
        tree.SetExpanded(Row(tree, "Big"), true);
        Assert.Equal([NotifyCollectionChangedAction.Reset], events);
        Assert.Equal(PageTreeModel.LargeChange + 20, tree.Rows.Count(r => r.Depth == 1));
        Assert.Equal("Tail", tree.Rows[^1].Title);
        events.Clear();
        tree.SetExpanded(Row(tree, "Child 000"), true);
        Assert.Equal([NotifyCollectionChangedAction.Add], events);
        Assert.Equal(PageRowKind.Empty, tree.Rows[At(tree, "Child 000") + 1].Kind);
    }

    [Fact] public void Favorites_lead_as_flat_shortcuts_and_only_the_tree_row_is_current()
    {
        var (library, tree, page) = Build();
        page["Organelles"].IsPinned = true; page["Plan"].IsPinned = true; library.FavoriteOrder.AddRange([page["Plan"].Id, page["Organelles"].Id]);
        library.Changed();
        tree.Attach();
        tree.SetCurrent(page["Plan"].Id);
        Assert.Equal("*Favorites | *Plan | *Organelles | — #Biology | Cells(2) | Genetics | — #Exams | Plan | — #Ungrouped | Ideas", Shape(tree));
        Assert.False(Row(tree, "Plan", PageRowKind.Favorite).IsCurrent);
        Assert.True(Row(tree, "Plan").IsCurrent);
        Assert.Equal("", Row(tree, "Organelles", PageRowKind.Favorite).FoldedCount);

        tree.SetExpanded(Row(tree, "Favorites", PageRowKind.FavoritesHeader), false);
        Assert.True(library.FavoritesFolded);
        Assert.StartsWith("*Favorites | — #Biology", Shape(tree));
    }

    [Fact] public void A_folded_group_is_remembered_for_the_next_tree()
    {
        var (library, tree, _) = Build();
        tree.Attach();
        tree.SetExpanded(Row(tree, "Biology", PageRowKind.Group), false);
        Assert.Contains(Biology, library.FoldedPageGroups);
        var next = new PageTreeModel(library); next.Attach();
        Assert.False(Row(next, "Biology", PageRowKind.Group).Expanded);
        next.SetExpanded(Row(next, "Biology", PageRowKind.Group), true);
        Assert.Empty(library.FoldedPageGroups);
    }

    [Fact] public void Revealing_a_page_unfolds_the_way_to_it_and_its_section()
    {
        var (_, tree, page) = Build();
        tree.Attach();
        tree.SetExpanded(Row(tree, "Biology", PageRowKind.Group), false);
        var row = tree.Reveal(page["Ribosomes"].Id);
        Assert.NotNull(row);
        Assert.Equal("#Biology | Cells | .Membranes | .Organelles | ..Ribosomes | Genetics | — #Exams | Plan | — #Ungrouped | Ideas", Shape(tree));
        Assert.Equal(2, tree.Reveal(page["Cells"].Id, unfold: true)!.ChildCount);
    }

    [Fact] public void Choosing_by_range_covers_the_tree_rows_between_and_ends_cleanly()
    {
        var (library, tree, page) = Build();
        page["Ideas"].IsPinned = true; library.Changed();
        tree.Attach(); tree.SetExpanded(Row(tree, "Cells"), true);
        var changes = 0; tree.SelectionChanged += () => changes++;
        tree.ToggleSelected(page["Membranes"].Id);
        Assert.True(tree.IsSelecting);
        tree.SelectRange(page["Plan"].Id);
        Assert.Equal(new[] { "Genetics", "Membranes", "Organelles", "Plan" }, tree.Selected.Select(library.Title).Order());
        Assert.False(Row(tree, "Ideas", PageRowKind.Favorite).IsSelected);
        Assert.True(Row(tree, "Organelles").IsSelected);
        tree.EndSelecting();
        Assert.False(tree.IsSelecting); Assert.Empty(tree.Selected);
        Assert.DoesNotContain(tree.Rows, r => r.IsSelected);
        Assert.Equal(3, changes);

        tree.SelectAll();
        Assert.Equal(tree.Rows.Count(r => r.Kind == PageRowKind.Page), tree.Selected.Count);
        library.Pages.Remove(page["Plan"]); library.Changed(); tree.Refresh();
        Assert.DoesNotContain(page["Plan"].Id, tree.Selected);
    }

    [Fact] public void Right_unfolds_then_steps_in_and_Left_folds_then_steps_out()
    {
        var (library, tree, page) = Build();
        page["Plan"].IsPinned = true; library.Changed();
        tree.Attach();
        var cells = Row(tree, "Cells");
        Assert.Same(cells, tree.Right(cells)); Assert.True(cells.Expanded);
        Assert.Same(Row(tree, "Membranes"), tree.Right(cells));
        var membranes = Row(tree, "Membranes");
        Assert.Same(membranes, tree.Right(membranes));
        Assert.Contains(tree.Rows, r => r.Kind == PageRowKind.Empty);
        Assert.Same(membranes, tree.Right(membranes));
        Assert.Same(membranes, tree.Left(membranes)); Assert.False(membranes.Expanded);
        Assert.Same(cells, tree.Left(membranes));
        Assert.Same(cells, tree.Left(cells)); Assert.False(cells.Expanded);
        Assert.Same(Row(tree, "Biology", PageRowKind.Group), tree.Left(cells));
        Assert.Same(Row(tree, "Favorites", PageRowKind.FavoritesHeader), tree.Left(Row(tree, "Plan", PageRowKind.Favorite)));
    }

    // ---- The drop table, row by row ----------------------------------------------------------

    private static (Library, PageTreeModel, Dictionary<string, NoteDocument>) Unfolded()
    {
        var (library, tree, page) = Build();
        page["Plan"].IsPinned = true; library.Changed();
        tree.Attach(); tree.SetExpanded(Row(tree, "Cells"), true);
        return (library, tree, page);
    }

    [Fact] public void Drop_on_the_top_third_of_a_page_goes_before_it_at_its_level()
    {
        var (_, tree, page) = Unfolded();
        var drop = tree.ResolveDrop(At(tree, "Organelles"), .1, [page["Ideas"].Id], false);
        Assert.Equal(PageDropKind.Before, drop.Kind); Assert.False(drop.LineBelow); Assert.Equal(1, drop.LineDepth);
        Assert.Equal(page["Cells"].Id, drop.Parent); Assert.Equal(page["Organelles"].Id, drop.Anchor); Assert.False(drop.After);
        Assert.True(drop.ShowsLine); Assert.False(drop.TintsRow);
    }

    [Fact] public void Drop_on_the_bottom_third_of_a_page_goes_after_it_at_its_level()
    {
        var (_, tree, page) = Unfolded();
        var drop = tree.ResolveDrop(At(tree, "Genetics"), .9, [page["Ideas"].Id], false);
        Assert.Equal(PageDropKind.After, drop.Kind); Assert.True(drop.LineBelow); Assert.Equal(0, drop.LineDepth);
        Assert.Null(drop.Parent); Assert.Equal(Biology, drop.Group); Assert.Equal(page["Genetics"].Id, drop.Anchor); Assert.True(drop.After);
    }

    [Fact] public void Drop_below_an_unfolded_page_becomes_its_first_subpage()
    {
        var (_, tree, page) = Unfolded();
        var drop = tree.ResolveDrop(At(tree, "Cells"), .9, [page["Ideas"].Id], false);
        Assert.Equal(PageDropKind.Before, drop.Kind); Assert.True(drop.LineBelow); Assert.Equal(1, drop.LineDepth);
        Assert.Equal(page["Cells"].Id, drop.Parent); Assert.Equal(page["Membranes"].Id, drop.Anchor);
    }

    [Fact] public void Drop_on_the_middle_of_a_page_makes_it_a_subpage_and_tints_that_row()
    {
        var (library, tree, page) = Unfolded();
        var at = At(tree, "Genetics");
        var drop = tree.ResolveDrop(at, .5, [page["Ideas"].Id], false);
        Assert.Equal(PageDropKind.Nest, drop.Kind); Assert.True(drop.TintsRow); Assert.False(drop.ShowsLine); Assert.Equal(at, drop.RowIndex);
        Assert.Equal(page["Genetics"].Id, drop.Parent);
        Assert.True(tree.ApplyDrop(drop, [page["Ideas"].Id]));
        Assert.Equal("move Ideas to Genetics group " + Biology.ToString()[..4] + " anchor none before selection 0", library.Calls.Single());
        Assert.Contains(page["Genetics"].Id, library.ExpandedNotePages);
    }

    [Fact] public void Drop_on_a_group_header_goes_to_the_top_of_that_group()
    {
        var (_, tree, page) = Unfolded();
        var drop = tree.ResolveDrop(At(tree, "Exams", PageRowKind.Group), .5, [page["Genetics"].Id], false);
        Assert.Equal(PageDropKind.GroupTop, drop.Kind); Assert.True(drop.LineBelow); Assert.Equal(0, drop.LineDepth);
        Assert.Null(drop.Parent); Assert.Equal(Exams, drop.Group); Assert.Equal(page["Plan"].Id, drop.Anchor); Assert.False(drop.After);
    }

    [Fact] public void Drop_below_the_last_row_stays_in_the_last_group()
    {
        var (_, tree, page) = Unfolded();
        var drop = tree.ResolveDrop(-1, .5, [page["Genetics"].Id], false);
        Assert.Equal(PageDropKind.After, drop.Kind); Assert.Equal(tree.Rows.Count - 1, drop.RowIndex); Assert.True(drop.LineBelow); Assert.Equal(0, drop.LineDepth);
        Assert.Null(drop.Group); Assert.Equal(page["Ideas"].Id, drop.Anchor); Assert.True(drop.After);
    }

    [Fact] public void Drop_on_the_empty_line_makes_it_a_subpage_of_the_page_above()
    {
        var (_, tree, page) = Unfolded();
        tree.SetExpanded(Row(tree, "Membranes"), true);
        var empty = tree.Rows.IndexOf(tree.Rows.First(r => r.Kind == PageRowKind.Empty));
        var drop = tree.ResolveDrop(empty, .5, [page["Ideas"].Id], false);
        Assert.Equal(PageDropKind.Nest, drop.Kind); Assert.Equal(empty - 1, drop.RowIndex); Assert.Equal(page["Membranes"].Id, drop.Parent);
    }

    [Fact] public void Drop_on_Favorites_places_a_favourite_with_a_line()
    {
        var (library, tree, page) = Unfolded();
        var header = tree.ResolveDrop(At(tree, "Favorites", PageRowKind.FavoritesHeader), .5, [page["Ideas"].Id], false);
        Assert.Equal(PageDropKind.Favorite, header.Kind); Assert.True(header.LineBelow); Assert.Equal(page["Plan"].Id, header.Anchor); Assert.False(header.After);
        var lower = tree.ResolveDrop(At(tree, "Plan", PageRowKind.Favorite), .7, [page["Ideas"].Id, page["Genetics"].Id], false);
        Assert.Equal(PageDropKind.Favorite, lower.Kind); Assert.True(lower.LineBelow); Assert.True(lower.After);
        Assert.True(tree.ApplyDrop(lower, [page["Ideas"].Id, page["Genetics"].Id]));
        Assert.Equal(["favorite Ideas anchor Plan after", "favorite Genetics anchor Ideas after"], library.Calls);
    }

    [Fact] public void Dragged_out_of_Favorites_a_page_is_unfavourited_and_within_it_reordered()
    {
        var (library, tree, page) = Unfolded();
        page["Ideas"].IsPinned = true; library.FavoriteOrder.AddRange([page["Plan"].Id, page["Ideas"].Id]); library.Changed(); tree.Refresh();
        var outside = tree.ResolveDrop(At(tree, "Genetics"), .5, [page["Plan"].Id], true);
        Assert.Equal(PageDropKind.Unfavorite, outside.Kind); Assert.False(outside.ShowsLine); Assert.False(outside.TintsRow);
        Assert.True(tree.ApplyDrop(outside, [page["Plan"].Id]));
        Assert.Equal("unfavorite Plan anchor none before", library.Calls.Single());
        var within = tree.ResolveDrop(At(tree, "Ideas", PageRowKind.Favorite), .8, [page["Plan"].Id], true);
        Assert.Equal(PageDropKind.Favorite, within.Kind); Assert.Equal(page["Ideas"].Id, within.Anchor); Assert.True(within.After);
        Assert.Equal(PageDropKind.None, tree.ResolveDrop(At(tree, "Plan", PageRowKind.Favorite), .5, [page["Plan"].Id], true).Kind);
    }

    [Fact] public void Nothing_happens_dropping_a_page_on_itself_or_inside_its_own_subpages()
    {
        var (_, tree, page) = Unfolded();
        foreach (var target in new[] { "Cells", "Membranes", "Organelles" })
            foreach (var fraction in new[] { .1, .5, .9 })
                Assert.Equal(PageDropKind.None, tree.ResolveDrop(At(tree, target), fraction, [page["Cells"].Id], false).Kind);
        var group = tree.ResolveDrop(At(tree, "Biology", PageRowKind.Group), .5, [page["Cells"].Id], false);
        Assert.Equal(PageDropKind.None, group.Kind);
    }

    [Fact] public void Carrying_a_page_shows_Favorites_even_empty_to_take_it()
    {
        var (_, tree, _) = Build();
        tree.Attach();
        Assert.DoesNotContain(tree.Rows, r => r.Kind == PageRowKind.FavoritesHeader);
        tree.SetCarrying(true);
        Assert.Equal(PageRowKind.FavoritesHeader, tree.Rows[0].Kind);
        Assert.True(tree.Rows[1].SeparatorBefore);
        tree.SetCarrying(false);
        Assert.DoesNotContain(tree.Rows, r => r.Kind == PageRowKind.FavoritesHeader);
    }

    [Fact] public void The_sibling_order_matches_the_dashboard_sort_for_every_sort()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var random = new Random(3);
                var vm = new MainViewModel(new AppSettings { EnableAutoSave = false, EnableAiFeatures = false }, false, false);
                var docs = Enumerable.Range(0, 300).Select(i => new NoteDocument
                {
                    Title = ((char)('a' + random.Next(6))).ToString() + random.Next(100),
                    LastModified = new DateTime(2026, 1, 1).AddMinutes(random.Next(5000)),
                    CreatedAt = new DateTime(2025, 1, 1).AddMinutes(random.Next(5000)),
                    IsPinned = random.Next(10) == 0,
                }).ToList();
                var cards = docs.Select(d => new NoteCardViewModel(d, _ => { }, _ => { }, _ => { }, _ => { })).ToList();
                ((BulkObservableCollection<NoteCardViewModel>)vm.Notes).AddRange(cards);
                foreach (var key in new[] { "last-modified-desc", "last-modified-asc", "created-at-desc", "created-at-asc", "title-asc", "title-desc" })
                {
                    vm.SelectedSortOptionKey = key;
                    var position = vm.OrderedPages().Select((page, i) => (page.Id, i)).ToDictionary(p => p.Id, p => p.i);
                    var sorted = docs.ToList(); sorted.Sort(vm.PageSiblingOrder());
                    // Pages may trade places only when tied on every key the dashboard sorts by.
                    var inversions = sorted.Zip(sorted.Skip(1)).Where(p => position[p.First.Id] > position[p.Second.Id]
                        && !(p.First.IsPinned == p.Second.IsPinned && p.First.Title == p.Second.Title && p.First.LastModified == p.Second.LastModified && p.First.CreatedAt == p.Second.CreatedAt))
                        .Select(p => $"{p.First.Title} before {p.Second.Title}").ToList();
                    Assert.True(inversions.Count == 0, key + ": " + string.Join(", ", inversions.Take(5)));
                }
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(40)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // ---- Move to… -----------------------------------------------------------------------------

    private static string Places(IEnumerable<PageMoveDestination> places)
        => string.Join(" | ", places.Select(d => d.IsGroup ? "#" + d.Title : d.FullPath));

    [Fact]
    public void Move_lists_each_group_top_then_its_pages_in_tree_order_with_their_paths()
    {
        var (library, _, page) = Build();
        var places = PageMoveDestinations.For(library, [page["Ideas"].Id]);
        // Ideas is at Ungrouped's top level: that place is not offered (nothing would change).
        Assert.Equal("#Biology | Biology / Cells | Biology / Cells / Membranes | Biology / Cells / Organelles | Biology / Cells / Organelles / Ribosomes | Biology / Genetics | #Exams | Exams / Plan",
            Places(places));
        var ribosomes = places.Single(p => p.Title == "Ribosomes");
        Assert.Equal((page["Ribosomes"].Id, (Guid?)Biology, "Biology / Cells / Organelles"), (ribosomes.Parent!.Value, ribosomes.Group, ribosomes.Path));
        Assert.True(places.First().IsGroup && places.First().Parent is null && places.First().Group == Biology);
    }

    [Fact]
    public void Move_never_offers_the_page_its_subpages_or_where_it_already_is()
    {
        var (library, _, page) = Build();
        var places = Places(PageMoveDestinations.For(library, [page["Organelles"].Id]));
        Assert.DoesNotContain("Organelles", places);
        Assert.DoesNotContain("Ribosomes", places);
        // Its parent (Cells) is where it is: not offered. Biology's top level is.
        Assert.Equal("#Biology | Biology / Cells / Membranes | Biology / Genetics | #Exams | Exams / Plan | #Ungrouped | Ungrouped / Ideas", places);
    }

    [Fact]
    public void Move_of_several_pages_leaves_out_all_their_branches_and_offers_both_places_they_came_from()
    {
        var (library, _, page) = Build();
        // Ribosomes is under Organelles, so it goes with it; Plan comes from elsewhere.
        var places = Places(PageMoveDestinations.For(library, [page["Organelles"].Id, page["Ribosomes"].Id, page["Plan"].Id]));
        Assert.Equal("#Biology | Biology / Cells | Biology / Cells / Membranes | Biology / Genetics | #Exams | #Ungrouped | Ungrouped / Ideas", places);
        Assert.Empty(PageMoveDestinations.For(library, [Guid.NewGuid()]));
    }

    [Fact]
    public void Move_search_matches_every_word_in_title_or_path_any_case_titles_first()
    {
        var (library, _, page) = Build();
        var all = PageMoveDestinations.For(library, [page["Ideas"].Id]);
        Assert.Same(all, PageMoveDestinations.Search(all, "   "));
        Assert.Equal("Biology / Cells / Organelles / Ribosomes", Places(PageMoveDestinations.Search(all, "ribo")));
        // "cells" names Cells itself first, then the pages under it (by their path).
        Assert.Equal("Biology / Cells | Biology / Cells / Membranes | Biology / Cells / Organelles | Biology / Cells / Organelles / Ribosomes",
            Places(PageMoveDestinations.Search(all, "CELLS")));
        Assert.Equal("Biology / Cells / Organelles | Biology / Cells / Organelles / Ribosomes", Places(PageMoveDestinations.Search(all, "bio organ")));
        Assert.Equal("#Exams | Exams / Plan", Places(PageMoveDestinations.Search(all, "exams")));
        Assert.Empty(PageMoveDestinations.Search(all, "nothing like it"));
    }
}
