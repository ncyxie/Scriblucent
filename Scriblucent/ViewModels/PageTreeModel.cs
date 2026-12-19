using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

internal enum PageRowKind { FavoritesHeader, Favorite, Group, Page, Empty }

/// <summary>One row of the pages tree. Kept for as long as its page (or group) is listed, so a
/// row on screen only ever changes what it shows; each property tells only of itself.</summary>
internal sealed class PageRow : INotifyPropertyChanged
{
    internal PageRow(PageRowKind kind, Guid id) { Kind = kind; Id = id; }

    public PageRowKind Kind { get; }
    /// <summary>The page; for a group header its group (<see cref="Guid.Empty"/>: ungrouped); for
    /// the empty line the page it stands under.</summary>
    public Guid Id { get; }
    public bool IsPage => Kind is PageRowKind.Page or PageRowKind.Favorite;
    public bool IsHeader => Kind is PageRowKind.Group or PageRowKind.FavoritesHeader;

    private string _title = "";
    private string? _icon, _groupColor;
    private int _depth, _childCount, _due;
    private bool _expanded, _isCurrent, _isSelected, _separatorBefore;

    public string Title { get => _title; internal set => Set(ref _title, value); }
    /// <summary>The page's own icon (an AppIconKind name), null for the default.</summary>
    public string? Icon { get => _icon; internal set => Set(ref _icon, value); }
    /// <summary>A group header's colour (#AARRGGBB), null for the app's own.</summary>
    public string? GroupColor { get => _groupColor; internal set => Set(ref _groupColor, value); }
    public int Depth { get => _depth; internal set => Set(ref _depth, value); }
    /// <summary>Subpages (a page), pages (a group or Favorites).</summary>
    public int ChildCount { get => _childCount; internal set { if (Set(ref _childCount, value)) Changed(nameof(FoldedCount)); } }
    /// <summary>Cards to review now: a set's own; for a group folded, its sets' together (unfolded,
    /// they show their own).</summary>
    public int Due { get => _due; internal set => Set(ref _due, value); }
    public bool Expanded { get => _expanded; internal set { if (Set(ref _expanded, value)) Changed(nameof(FoldedCount)); } }
    /// <summary>The page open in front (its row in the tree, never its Favorites shortcut).</summary>
    public bool IsCurrent { get => _isCurrent; internal set => Set(ref _isCurrent, value); }
    public bool IsSelected { get => _isSelected; internal set => Set(ref _isSelected, value); }
    /// <summary>A section after the first is set apart by the sidebar's line.</summary>
    public bool SeparatorBefore { get => _separatorBefore; internal set => Set(ref _separatorBefore, value); }
    public Guid? ParentId { get; internal set; }
    public Guid? GroupId { get; internal set; }
    /// <summary>The count shown while folded: unfolded, the pages show themselves.</summary>
    public string FoldedCount => _childCount > 0 && !_expanded && Kind != PageRowKind.Favorite ? _childCount.ToString() : "";

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Changed(name!); return true;
    }
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public override string ToString() => $"{Kind} {Title}";
}

internal enum PageDropKind { None, Before, After, Nest, GroupTop, Favorite, Unfavorite }

/// <summary>Where a carried page would land, and the one sign that shows it: a line in the gap
/// (above or below <see cref="RowIndex"/>, indented to <see cref="LineDepth"/>), or the row's own
/// tint (<see cref="PageDropKind.Nest"/>). Nothing for a place it cannot go.</summary>
internal sealed record PageDrop(PageDropKind Kind, int RowIndex = -1, bool LineBelow = false, int LineDepth = 0,
    Guid? Parent = null, Guid? Group = null, Guid? Anchor = null, bool After = false)
{
    public static readonly PageDrop None = new(PageDropKind.None);
    public bool ShowsLine => Kind is PageDropKind.Before or PageDropKind.After or PageDropKind.GroupTop or PageDropKind.Favorite;
    public bool TintsRow => Kind == PageDropKind.Nest;
}

/// <summary>
/// The pages tree as rows: Favorites, then each group's pages with their unfolded subpages, in the
/// dashboard's order. Knows nothing of the screen. It reads the library only when the library
/// says it changed, and only while it is attached (the panel open); folding, unfolding and search
/// walk only what is shown. Rows are kept and moved, never rebuilt, so the list changes by
/// exactly the rows that came or went.
/// </summary>
internal sealed class PageTreeModel
{
    internal static readonly Guid FavoritesId = new("5f0a7c2e-0d1b-4c3a-9e6f-fa7a0b1e5ce1");
    private readonly ITreeSource _source;

    public PageRowCollection Rows { get; } = [];
    public string Query { get; private set; } = "";
    public Guid? CurrentId { get; private set; }
    /// <summary>While a page is carried, Favorites shows itself even empty, to take it.</summary>
    public bool ShowsFavoritesDropZone { get; private set; }
    public bool IsAttached { get; private set; }
    /// <summary>The library changed while attached: <see cref="Refresh"/> when convenient (the
    /// view does, once, after the burst).</summary>
    public event Action? Invalidated;
    public event Action? SelectionChanged;

    public PageTreeModel(ITreeSource source) => _source = source;

    // ---- What the library holds ----------------------------------------------------------------

    private long _version = -1;
    private Comparison<ITreeItem> _order = (_, _) => 0;
    private ITreeIndex _index = new FlatTreeIndex([]);
    private readonly Dictionary<Guid, List<ITreeItem>> _children = [];
    private readonly Dictionary<Guid, List<ITreeItem>> _roots = [];
    private IReadOnlyList<PageTreeGroup> _groups = [];
    private IReadOnlyList<ITreeItem> _favorites = [];
    private readonly HashSet<Guid> _pendingPages = [];
    private bool _pendingAll = true;

    private static Guid GroupKey(Guid? group) => group ?? Guid.Empty;

    public void Attach()
    {
        if (IsAttached) return;
        IsAttached = true;
        _source.PageTreeChanged += SourceChanged;
        if (_source.PageTreeVersion != _version) _pendingAll = true;
        Refresh();
    }

    /// <summary>The panel closed: the tree hears nothing and does nothing until opened again.</summary>
    public void Detach()
    {
        if (!IsAttached) return;
        IsAttached = false;
        _source.PageTreeChanged -= SourceChanged;
    }

    private void SourceChanged(object? sender, PageTreeChangedEventArgs e)
    {
        if (e.Pages is null) _pendingAll = true; else _pendingPages.UnionWith(e.Pages);
        Invalidated?.Invoke();
    }

    private void Read()
    {
        if (_pendingAll)
        {
            _order = _source.TreeOrder();
            _index = _source.TreeIndex();
            _children.Clear(); _roots.Clear();
            foreach (var page in _index.Items)
            {
                var list = page.ParentNoteId is Guid parent && _index.Contains(parent)
                    ? Bucket(_children, parent) : Bucket(_roots, GroupKey(page.GroupId));
                list.Add(page);
            }
            foreach (var list in _children.Values) list.Sort(_order);
            foreach (var list in _roots.Values) list.Sort(_order);
            _groups = _source.PageGroups();
            _favorites = _source.TreeFavorites();
        }
        else if (_pendingPages.Count > 0)
        {
            // Pages saved from their editors: only their places among their siblings may change.
            _order = _source.TreeOrder();
            var favorites = false;
            foreach (var id in _pendingPages)
            {
                if (_index.Find(id) is not { } page) { _pendingAll = true; Read(); return; }
                var siblings = page.ParentNoteId is Guid parent && _children.TryGetValue(parent, out var under) ? under
                    : _roots.GetValueOrDefault(GroupKey(page.GroupId));
                siblings?.Sort(_order);
                favorites |= page.IsPinned;
            }
            if (favorites) _favorites = _source.TreeFavorites();
        }
        _pendingAll = false; _pendingPages.Clear();
        _version = _source.PageTreeVersion;
        _matches = null; _matchedQuery = ""; _due.Clear();
        _selected.RemoveWhere(id => !_index.Contains(id));
    }

    private static List<ITreeItem> Bucket(Dictionary<Guid, List<ITreeItem>> map, Guid key)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        return list;
    }

    private IReadOnlyList<ITreeItem> ChildrenOf(Guid id) => _children.TryGetValue(id, out var list) ? list : [];

    /// <summary>A page's place, as its ancestors' titles (up to four), for its tooltip.</summary>
    public string PathOf(Guid id) => string.Join(" / ", _index.AncestorTail(id).Select(n => n.Title));

    public ITreeItem? Page(Guid id) => _index.Find(id);

    /// <summary>Whether its documents can stand under one another (pages do).</summary>
    public bool Nests => _source.Nests;
    public TreeSourceState State => _source.State;

    // ---- Folding, search, current page ---------------------------------------------------------

    public bool IsExpanded(PageRow row) => row.Kind switch
    {
        PageRowKind.Page => _source.Nests && (_source.ExpandedNotePages.Contains(row.Id) || Query.Length > 0),
        PageRowKind.Group => !_source.FoldedPageGroups.Contains(row.Id) || Query.Length > 0,
        PageRowKind.FavoritesHeader => !_source.FavoritesFolded,
        _ => false,
    };

    public void SetExpanded(PageRow row, bool expanded)
    {
        switch (row.Kind)
        {
            case PageRowKind.Page when _source.Nests:
                if (expanded ? !_source.ExpandedNotePages.Add(row.Id) : !_source.ExpandedNotePages.Remove(row.Id)) return;
                _source.SavePagePreferences(); break;
            case PageRowKind.Group:
                if (expanded ? !_source.FoldedPageGroups.Remove(row.Id) : !_source.FoldedPageGroups.Add(row.Id)) return;
                _source.SavePagePreferences(); break;
            case PageRowKind.FavoritesHeader:
                if (_source.FavoritesFolded == !expanded) return;
                _source.FavoritesFolded = !expanded; _source.SavePagePreferences(); break;
            default: return;
        }
        Refresh();
    }

    public void ToggleExpanded(PageRow row) => SetExpanded(row, !row.Expanded);

    private string _matchedQuery = "";
    private HashSet<Guid>? _matches;

    /// <summary>Filters by title as typed: matches with their ancestors, all unfolded.</summary>
    public void Search(string query)
    {
        query = query.Trim();
        if (query == Query) return;
        Query = query; Refresh();
    }

    public void SetCurrent(Guid? id)
    {
        if (CurrentId == id) return;
        CurrentId = id;
        foreach (var row in Rows) row.IsCurrent = row.Kind == PageRowKind.Page && row.Id == id;
    }

    /// <summary>Unfolds the way to a page (and the page itself when asked: its subpages shown) and
    /// returns its row.</summary>
    public PageRow? Reveal(Guid id, bool unfold = false)
    {
        if (!IsAttached) return null;
        if (_pendingAll || _pendingPages.Count > 0) Read();
        // A page just made is opened before the library says it has changed: read again for it, or
        // there would be no row to bring into sight.
        if (!_index.Contains(id)) { _pendingAll = true; Read(); }
        if (_index.Find(id) is not { } page) return null;
        var changed = false;
        foreach (var ancestor in _index.Ancestors(id)) changed |= _source.ExpandedNotePages.Add(ancestor.Id);
        if (unfold) changed |= _source.ExpandedNotePages.Add(id);
        var root = _index.Ancestors(id).FirstOrDefault() ?? page;
        changed |= _source.FoldedPageGroups.Remove(GroupKey(root.GroupId));
        if (changed) _source.SavePagePreferences();
        Refresh();
        return RowOf(PageRowKind.Page, id);
    }

    public PageRow? RowOf(PageRowKind kind, Guid id)
    {
        foreach (var row in Rows) if (row.Kind == kind && row.Id == id) return row;
        return null;
    }

    // ---- Rows -----------------------------------------------------------------------------------

    private readonly Dictionary<(PageRowKind, Guid), PageRow> _rows = [];
    private readonly List<PageRow> _next = [];
    private readonly HashSet<(PageRowKind, Guid)> _listed = [];

    /// <summary>Lists the rows as they now are, changing the list by exactly what came or went.</summary>
    public void Refresh()
    {
        if (!IsAttached) return;
        if (_pendingAll || _pendingPages.Count > 0) Read();
        _next.Clear(); _listed.Clear();
        var searching = Query.Length > 0;
        if (searching) Match();

        var favorites = !searching ? _favorites.Where(p => _index.Contains(p.Id)).ToList() : [];
        if (favorites.Count > 0 || (ShowsFavoritesDropZone && !searching))
        {
            var header = Take(PageRowKind.FavoritesHeader, FavoritesId);
            header.Title = Localization.LocalizationService.GetString("Favorites");
            header.ChildCount = favorites.Count; header.Expanded = !_source.FavoritesFolded; header.SeparatorBefore = false;
            if (header.Expanded)
                foreach (var page in favorites)
                {
                    var row = Take(PageRowKind.Favorite, page.Id);
                    Fill(row, page, 0); row.ChildCount = 0; row.Expanded = false; row.IsCurrent = false;
                }
            header.Due = header.Expanded ? 0 : DueIn(favorites);
        }
        foreach (var group in _groups)
        {
            var key = GroupKey(group.Id);
            var roots = _roots.GetValueOrDefault(key) is { } all ? all.Where(Visible).ToList() : [];
            if (roots.Count == 0) continue;
            var header = Take(PageRowKind.Group, key);
            header.Title = group.Name; header.GroupColor = group.Color; header.GroupId = group.Id;
            header.ChildCount = roots.Count; header.Expanded = IsExpanded(header); header.SeparatorBefore = _next.Count > 1;
            header.Due = header.Expanded ? 0 : DueIn(roots);
            if (!header.Expanded) continue;
            foreach (var root in roots) Walk(root, 0);
        }
        Apply();
        SyncSelection();
    }

    private bool Visible(ITreeItem page) => _matches is null || Query.Length == 0 || _matches.Contains(page.Id);

    private void Walk(ITreeItem page, int depth)
    {
        var row = Take(PageRowKind.Page, page.Id);
        var children = ChildrenOf(page.Id);
        Fill(row, page, depth);
        row.ChildCount = children.Count; row.Expanded = IsExpanded(row); row.IsCurrent = page.Id == CurrentId;
        if (!row.Expanded) return;
        var shown = 0;
        foreach (var child in children)
            if (Visible(child)) { Walk(child, depth + 1); shown++; }
        if (shown == 0 && Query.Length == 0)
        {
            var empty = Take(PageRowKind.Empty, page.Id);
            empty.Depth = depth + 1; empty.ParentId = page.Id; empty.GroupId = page.GroupId;
            empty.Title = Localization.LocalizationService.GetString("NoPagesInside");
        }
    }

    // ---- Titles as their open tabs show them ---------------------------------------------------

    private readonly Dictionary<Guid, string> _liveTitles = [];

    /// <summary>A page's title as its open tab shows it, typed but not yet saved (null when the
    /// tab closes): its rows follow at once, as the tab does.</summary>
    public void SetLiveTitle(Guid id, string? title)
    {
        if (title is null) { if (!_liveTitles.Remove(id)) return; }
        else if (_liveTitles.TryGetValue(id, out var known) && known == title) return;
        else _liveTitles[id] = title;
        var shown = TitleOf(id, _index.Find(id)?.Title);
        foreach (var kind in (ReadOnlySpan<PageRowKind>)[PageRowKind.Page, PageRowKind.Favorite])
            if (_rows.TryGetValue((kind, id), out var row)) row.Title = shown;
    }

    /// <summary>A page's title as its open tab shows it now (typed, perhaps not yet saved), or null.</summary>
    public string? LiveTitleOf(Guid id) => _liveTitles.GetValueOrDefault(id);

    private string TitleOf(Guid id, string? saved)
    {
        var title = _liveTitles.TryGetValue(id, out var live) ? live : saved;
        return string.IsNullOrWhiteSpace(title) ? Localization.LocalizationService.GetString("Untitled") : title;
    }

    private void Fill(PageRow row, ITreeItem page, int depth)
    {
        row.Title = TitleOf(page.Id, page.Title);
        row.Icon = page.Icon; row.Depth = depth; row.ParentId = page.ParentNoteId; row.GroupId = page.GroupId;
        row.SeparatorBefore = false; row.Due = DueOf(page);
    }

    // Counted once each time the library is read, not at every keystroke of a search.
    private readonly Dictionary<Guid, int> _due = [];
    private int DueOf(ITreeItem item)
    {
        if (!_source.CountsDue) return 0;
        if (!_due.TryGetValue(item.Id, out var due)) _due[item.Id] = due = _source.DueOf(item);
        return due;
    }
    private int DueIn(List<ITreeItem> items) => _source.CountsDue ? items.Sum(DueOf) : 0;

    private PageRow Take(PageRowKind kind, Guid id)
    {
        if (!_rows.TryGetValue((kind, id), out var row)) _rows[(kind, id)] = row = new PageRow(kind, id);
        if (_listed.Add((kind, id))) _next.Add(row);
        return row;
    }

    /// <summary>Matches and their ancestors. Narrowing a search looks only at what still matched.</summary>
    private void Match()
    {
        var narrowing = _matches is not null && _matchedQuery.Length > 0 && Query.StartsWith(_matchedQuery, StringComparison.OrdinalIgnoreCase);
        var candidates = narrowing ? _matches!.Select(_index.Find).OfType<ITreeItem>() : _index.Items;
        var hits = candidates.Where(p => p.Title.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToList();
        var shown = new HashSet<Guid>();
        foreach (var hit in hits)
        {
            if (!shown.Add(hit.Id)) continue;
            foreach (var ancestor in _index.Ancestors(hit.Id)) shown.Add(ancestor.Id);
        }
        _matches = shown; _matchedQuery = Query;
    }

    /// <summary>Rows changed beyond which the list is told of one replacement.</summary>
    internal const int LargeChange = 96;

    /// <summary>The rows the list has drawn, as (first, end): set by the view. A list drops the
    /// drawn row of each row taken out and builds one for each row put in, so within these the
    /// change is told as rows replaced in place (each drawn row kept, shown another row); rows
    /// leave and arrive only past them.</summary>
    internal Func<(int First, int End)>? Drawn { get; set; }

    /// <summary>Most rows told as replaced in place in one change (beyond, as before).</summary>
    internal const int MostReplaced = 160;

    private void Apply()
    {
        int start = 0;
        while (start < Rows.Count && start < _next.Count && ReferenceEquals(Rows[start], _next[start])) start++;
        if (Drawn?.Invoke() is var (first, end) && end > first && start < end)
        {
            // Through the drawn rows (and a few past, the list's own reserve), row for row.
            var through = Math.Min(Math.Min(end + 8, Rows.Count), _next.Count);
            if (through - start <= MostReplaced && start >= first - MostReplaced)
            {
                for (; start < through; start++)
                    if (!ReferenceEquals(Rows[start], _next[start])) Rows[start] = _next[start];
                while (start < Rows.Count && start < _next.Count && ReferenceEquals(Rows[start], _next[start])) start++;
            }
        }
        ApplyFrom(start);
    }

    private void ApplyFrom(int start)
    {
        // Same rows at both ends stay; only the middle is replaced, row by row (never a reset).
        int oldEnd = Rows.Count, newEnd = _next.Count;
        while (oldEnd > start && newEnd > start && ReferenceEquals(Rows[oldEnd - 1], _next[newEnd - 1])) { oldEnd--; newEnd--; }
        // A row moved within the middle (search narrowing, a reorder) is taken out and put back.
        // A change too large for that (a search reaching thousands of pages, a wide branch
        // unfolded) is told as one replacement: each insert or removal costs the list a walk of
        // its items, so row by row grows with the square of the rows.
        if ((oldEnd - start) + (newEnd - start) > LargeChange) { Rows.ReplaceAll(_next); }
        else
        {
            for (var i = oldEnd - 1; i >= start; i--) Rows.RemoveAt(i);
            for (var i = start; i < newEnd; i++) Rows.Insert(i, _next[i]);
        }
        if (_rows.Count > Rows.Count * 4 + 256)
        {
            // Pages long gone: their rows let go.
            var keep = Rows.Select(r => (r.Kind, r.Id)).ToHashSet();
            foreach (var key in _rows.Keys.Where(k => !keep.Contains(k)).ToList()) _rows.Remove(key);
        }
    }

    // ---- Choosing several pages ----------------------------------------------------------------

    private readonly HashSet<Guid> _selected = [];
    private Guid? _anchor;
    public bool IsSelecting { get; private set; }
    public IReadOnlyCollection<Guid> Selected => _selected;

    public void BeginSelecting(Guid? first = null)
    {
        IsSelecting = true;
        if (first is Guid id && _index.Contains(id)) { _selected.Add(id); _anchor = id; }
        SyncSelection(); SelectionChanged?.Invoke();
    }

    public void ToggleSelected(Guid id)
    {
        if (!_index.Contains(id)) return;
        IsSelecting = true;
        if (!_selected.Remove(id)) _selected.Add(id);
        _anchor = id;
        SyncSelection(); SelectionChanged?.Invoke();
    }

    /// <summary>Everything listed from the last page chosen (or the page open) to this one.</summary>
    public void SelectRange(Guid id)
    {
        if (!_index.Contains(id)) return;
        IsSelecting = true;
        var pages = Rows.Where(r => r.Kind == PageRowKind.Page).Select(r => r.Id).ToList();
        var to = pages.IndexOf(id);
        var from = _anchor is Guid a && pages.IndexOf(a) is var i and >= 0 ? i : CurrentId is Guid c && pages.IndexOf(c) is var j and >= 0 ? j : to;
        if (to < 0) { _selected.Add(id); }
        else for (var k = Math.Min(from, to); k <= Math.Max(from, to); k++) _selected.Add(pages[k]);
        _anchor ??= id;
        SyncSelection(); SelectionChanged?.Invoke();
    }

    public void SelectAll()
    {
        IsSelecting = true;
        foreach (var row in Rows) if (row.Kind == PageRowKind.Page) _selected.Add(row.Id);
        SyncSelection(); SelectionChanged?.Invoke();
    }

    public void EndSelecting()
    {
        if (!IsSelecting && _selected.Count == 0) return;
        IsSelecting = false; _selected.Clear(); _anchor = null;
        SyncSelection(); SelectionChanged?.Invoke();
    }

    private void SyncSelection()
    {
        foreach (var row in Rows) row.IsSelected = row.IsPage && _selected.Contains(row.Id);
    }

    // ---- Keyboard ------------------------------------------------------------------------------

    /// <summary>Right: unfolds; unfolded already, the first row inside. Returns where focus goes.</summary>
    public PageRow Right(PageRow row)
    {
        if (row.Kind is PageRowKind.Page or PageRowKind.Group or PageRowKind.FavoritesHeader)
        {
            if (!row.Expanded) { SetExpanded(row, true); return row; }
            var at = Rows.IndexOf(row);
            if (at >= 0 && at + 1 < Rows.Count && Rows[at + 1] is { } next && next.Kind != PageRowKind.Empty
                && (row.IsHeader || (next.Kind == PageRowKind.Page && next.Depth == row.Depth + 1))) return next;
        }
        return row;
    }

    /// <summary>Left: folds; folded already, the row it sits under (its parent, or its section).</summary>
    public PageRow Left(PageRow row)
    {
        if ((row.Kind is PageRowKind.Page or PageRowKind.Group or PageRowKind.FavoritesHeader) && row.Expanded && (row.ChildCount > 0 || row.Kind == PageRowKind.Page))
        { SetExpanded(row, false); return row; }
        return row.Kind switch
        {
            PageRowKind.Page when row.ParentId is Guid parent && RowOf(PageRowKind.Page, parent) is { } up => up,
            PageRowKind.Page => RowOf(PageRowKind.Group, GroupKey(row.GroupId)) ?? row,
            PageRowKind.Favorite => RowOf(PageRowKind.FavoritesHeader, FavoritesId) ?? row,
            _ => row,
        };
    }

    // ---- Carrying pages ------------------------------------------------------------------------

    /// <summary>Shows Favorites (even empty) while a page from the tree is carried, and hides it after.</summary>
    public void SetCarrying(bool carrying)
    {
        if (ShowsFavoritesDropZone == carrying) return;
        ShowsFavoritesDropZone = carrying; Refresh();
    }

    /// <summary>Where carried pages would land over a row (<paramref name="rowIndex"/> -1: below
    /// the last row), the pointer <paramref name="fraction"/> of the way down it.</summary>
    public PageDrop ResolveDrop(int rowIndex, double fraction, IReadOnlyCollection<Guid> carried, bool fromFavorites)
    {
        if (carried.Count == 0) return PageDrop.None;
        var primary = carried.First();
        if (rowIndex >= Rows.Count) rowIndex = -1;

        if (fromFavorites)
        {
            var row = rowIndex >= 0 ? Rows[rowIndex] : null;
            if (row?.Kind is PageRowKind.FavoritesHeader or PageRowKind.Favorite) return FavoriteDrop(row, rowIndex, fraction, primary);
            return new PageDrop(PageDropKind.Unfavorite);
        }

        if (rowIndex < 0)
        {
            // Below everything: after the last group's last top-level page, never out of its group.
            for (var i = Rows.Count - 1; i >= 0; i--)
                if (Rows[i].Kind == PageRowKind.Group)
                {
                    var group = Rows[i];
                    var last = _roots.GetValueOrDefault(group.Id)?.LastOrDefault(Visible);
                    if (last is null) return PageDrop.None;
                    return Checked(new PageDrop(PageDropKind.After, Rows.Count - 1, true, 0, null, group.GroupId, last.Id, true), carried);
                }
            return PageDrop.None;
        }

        var over = Rows[rowIndex];
        switch (over.Kind)
        {
            case PageRowKind.FavoritesHeader:
            case PageRowKind.Favorite:
                if (carried.All(id => _favorites.Any(f => f.Id == id)) && over.Kind == PageRowKind.Favorite && over.Id == primary) return PageDrop.None;
                return FavoriteDrop(over, rowIndex, fraction, primary);
            case PageRowKind.Group:
            {
                var first = _roots.GetValueOrDefault(over.Id)?.FirstOrDefault(Visible);
                if (first is not null && carried.Contains(first.Id) && carried.Count == 1) return PageDrop.None;
                return Checked(new PageDrop(PageDropKind.GroupTop, rowIndex, true, 0, null, over.GroupId, first?.Id, false), carried);
            }
            case PageRowKind.Empty:
                return Checked(new PageDrop(PageDropKind.Nest, rowIndex - 1, Parent: over.Id, Group: over.GroupId), carried);
            case PageRowKind.Page:
            {
                if (carried.Contains(over.Id) || _index.Ancestors(over.Id).Any(a => carried.Contains(a.Id))) return PageDrop.None;
                // Nothing goes into what holds nothing: only before it or after it.
                var (above, below) = _source.Nests ? (1 / 3.0, 2 / 3.0) : (.5, .5);
                if (fraction < above)
                    return Checked(new PageDrop(PageDropKind.Before, rowIndex, false, over.Depth, over.ParentId, over.GroupId, over.Id, false), carried);
                if (fraction > below || !_source.Nests)
                {
                    // Below an unfolded page with subpages showing: its first subpage, as Notion does.
                    if (over.Expanded && rowIndex + 1 < Rows.Count && Rows[rowIndex + 1] is { Kind: PageRowKind.Page } child && child.Depth == over.Depth + 1)
                        return carried.Contains(child.Id) ? PageDrop.None
                            : Checked(new PageDrop(PageDropKind.Before, rowIndex, true, over.Depth + 1, over.Id, over.GroupId, child.Id, false), carried);
                    return Checked(new PageDrop(PageDropKind.After, rowIndex, true, over.Depth, over.ParentId, over.GroupId, over.Id, true), carried);
                }
                return Checked(new PageDrop(PageDropKind.Nest, rowIndex, Parent: over.Id, Group: over.GroupId), carried);
            }
        }
        return PageDrop.None;
    }

    private PageDrop FavoriteDrop(PageRow over, int rowIndex, double fraction, Guid primary)
    {
        if (over.Kind == PageRowKind.FavoritesHeader)
        {
            var first = _favorites.FirstOrDefault(f => f.Id != primary);
            return new PageDrop(PageDropKind.Favorite, rowIndex, true, 0, Anchor: first?.Id, After: false);
        }
        if (over.Id == primary) return PageDrop.None;
        var below = fraction >= .5;
        return new PageDrop(PageDropKind.Favorite, rowIndex, below, 0, Anchor: over.Id, After: below);
    }

    /// <summary>Nothing where a carried page cannot go: into itself or its own subpages.</summary>
    private PageDrop Checked(PageDrop drop, IReadOnlyCollection<Guid> carried)
    {
        var roots = carried.Where(id => _index.Contains(id) && !_index.Ancestors(id).Any(a => carried.Contains(a.Id)));
        return roots.All(id => _index.CanMove(id, drop.Parent)) ? drop : PageDrop.None;
    }

    /// <summary>Puts the carried pages where <paramref name="drop"/> says.</summary>
    public bool ApplyDrop(PageDrop drop, IReadOnlyList<Guid> carried)
    {
        if (carried.Count == 0) return false;
        var primary = carried[0];
        var selection = carried.Count > 1 ? carried.ToHashSet() : null;
        switch (drop.Kind)
        {
            case PageDropKind.Before:
            case PageDropKind.After:
            case PageDropKind.GroupTop:
                return _source.MovePage(primary, drop.Parent, drop.Group, drop.Anchor, drop.After, selection);
            case PageDropKind.Nest:
                if (!_source.MovePage(primary, drop.Parent, drop.Group, null, false, selection)) return false;
                if (drop.Parent is Guid parent && _source.ExpandedNotePages.Add(parent)) _source.SavePagePreferences();
                return true;
            case PageDropKind.Favorite:
            {
                Guid? anchor = drop.Anchor; var after = drop.After; var done = false;
                // Several carried at once are one step: one Ctrl+Z takes them all back out.
                _source.AsOneStep(() =>
                {
                    foreach (var id in carried)
                    {
                        done |= _source.SetFavorite(id, true, anchor, after);
                        anchor = id; after = true;
                    }
                });
                return done;
            }
            case PageDropKind.Unfavorite:
                return _source.SetFavorite(primary, false);
        }
        return false;
    }
}

/// <summary>The tree's rows; a large change can be made at once, told as one reset.</summary>
internal sealed class PageRowCollection : ObservableCollection<PageRow>
{
    public void ReplaceAll(IEnumerable<PageRow> rows)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var row in rows) Items.Add(row);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
    }
}
