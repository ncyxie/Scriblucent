using System.ComponentModel;
using System.Runtime.CompilerServices;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Localization;
namespace Scriblucent.ViewModels;

/// <summary>Metadata-only navigation and selection, independent of the dashboard behind the workspace.</summary>
internal sealed class PageNavigatorModel(MainViewModel library) : ICollectionSelectionScope
{
    internal sealed class Row : INotifyPropertyChanged
    {
        internal Row(NoteDocument page) { Page = page; }
        public NoteDocument Page { get; }
        public string Title { get; private set; } = "";
        public int Depth { get; private set; }
        public bool Expanded { get; private set; }
        public bool IsCurrent { get; private set; }
        public bool IsGroup { get; private set; }
        public int Children { get; private set; }
        /// <summary>A group's own colour, for its header's bar (null: the app's accent).</summary>
        public System.Windows.Media.Brush? GroupBrush { get; private set; }
        // Contents keep clear of the list's floating scrollbar on the right; surfaces span it.
        public System.Windows.Thickness Indent => new(Math.Min(Depth,12)*16,0,14,0);
        /// <summary>Where the row's checkbox stands while choosing: centred in the icon column, at its depth.</summary>
        // The compact checkbox (32 scaled by 16/22) centred on the icon column's centre (24).
        public System.Windows.Thickness SelectionInset => new(Math.Min(Depth,12)*16+24-32*(16.0/22)/2,0,0,0);
        /// <summary>A group after the first is set apart by the sidebar's line between blocks.</summary>
        public bool SeparatorBefore { get; private set; }
        /// <summary>A page listed again in Favorites (its place in the tree is its other row).</summary>
        public bool IsFavorite { get; private set; }
        /// <summary>The Favorites section's own header.</summary>
        public bool IsFavoritesHeader { get; private set; }
        public System.Windows.Visibility ChevronVisibility => Children > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;
        public string Count => Children > 0 ? Children.ToString() : "";
        /// <summary>The count of subpages while they are folded away; unfolded, they show themselves.</summary>
        public string FoldedCount => Children > 0 && !Expanded ? Children.ToString() : "";
        public string Path => _path();
        private Func<string> _path = () => "";
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Update(int depth,bool expanded,int children,bool current,bool group,Func<string> path,System.Windows.Media.Brush? groupBrush=null,bool separatorBefore=false,bool favorite=false,bool favoritesHeader=false)
        {
            var changed = Title != Page.Title || Depth != depth || Expanded != expanded || Children != children || IsCurrent != current || IsGroup != group || !ReferenceEquals(GroupBrush,groupBrush) || SeparatorBefore != separatorBefore || IsFavorite != favorite || IsFavoritesHeader != favoritesHeader;
            Title=Page.Title; Depth=depth; Expanded=expanded; Children=children; IsCurrent=current; IsGroup=group; _path=path; GroupBrush=groupBrush; SeparatorBefore=separatorBefore; IsFavorite=favorite; IsFavoritesHeader=favoritesHeader;
            if (changed) PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
        }
    }
    internal BulkObservableCollection<Row> Rows { get; } = new();
    internal string Query { get; set; } = "";
    internal Guid? CurrentId { get; set; }
    internal HashSet<Guid> Excluded { get; set; } = [];
    /// <summary>Whether the list opens with Favorites, as Notion's sidebar does (not in pickers).</summary>
    internal bool ShowsFavorites { get; init; }
    /// <summary>While a page is carried, Favorites shows itself even empty, to take it.</summary>
    internal bool ShowsFavoritesDropZone { get; set; }
    /// <summary>The Favorites header's id: it folds like a group, and is never a page.</summary>
    internal static readonly Guid FavoritesId = new("5f0a7c2e-0d1b-4c3a-9e6f-fa7a0b1e5ce1");
    private readonly HashSet<Guid> _collapsedGroups = [];
    private readonly Dictionary<Guid,Row> _cache = [];
    private readonly Dictionary<Guid,Row> _favoriteCache = [];
    private readonly HashSet<Guid> _selected = [];
    private Guid? _anchor;
    internal IReadOnlySet<Guid> Selected => _selected;
    internal void Reveal(Guid id)
    {
        CurrentId=id;
        foreach(var parent in library.PageHierarchy().Ancestors(id)) library.ExpandedNotePages.Add(parent.Id);
        if(library.PageHierarchy().Notes.TryGetValue(id,out var note)) { library.ExpandedNotePages.Add(id); if(note.GroupId is Guid group) _collapsedGroups.Remove(group); }
        Refresh();
    }
    internal void ToggleExpansion(Row row)
    {
        if(row.IsGroup) { if(!_collapsedGroups.Add(row.Page.Id)) _collapsedGroups.Remove(row.Page.Id); }
        else { if(!library.ExpandedNotePages.Add(row.Page.Id)) library.ExpandedNotePages.Remove(row.Page.Id); library.SavePagePreferences(); }
        Refresh();
    }
    internal void Refresh()
    {
        var pages=library.OrderedPages().ToList(); var index=new NoteHierarchy(pages);
        var matching=pages.Where(n=>n.Title.Contains(Query,StringComparison.CurrentCultureIgnoreCase)).Select(n=>n.Id).ToHashSet();
        var visible=new HashSet<Guid>(matching); bool filtering=Query.Length>0;
        if(filtering) foreach(var id in matching) { var next=id; while(index.Notes.TryGetValue(next,out var n) && n.ParentNoteId is Guid p && visible.Add(p)) next=p; }
        var children=pages.Where(n=>n.ParentNoteId.HasValue).GroupBy(n=>n.ParentNoteId!.Value).ToDictionary(g=>g.Key,g=>g.ToList());
        var result=new List<Row>();
        void Add(NoteDocument page,int depth,bool expanded,int count,bool group,System.Windows.Media.Brush? brush=null)
        {
            if(!_cache.TryGetValue(page.Id,out var row) || group && row.Title!=page.Title) _cache[page.Id]=row=new Row(page);
            row.Update(depth,expanded,count,page.Id==CurrentId,group,()=>string.Join(" / ",index.AncestorTail(page.Id).Select(n=>n.Title)),brush,group && result.Count>0);
            result.Add(row);
        }
        // Favorites first, as in Notion's sidebar: the pinned pages, in the dashboard's order, each
        // also in its place in the tree. Not while searching (the tree shows the matches).
        // In the order people gave them; pages pinned elsewhere follow, in the dashboard's order.
        var favoriteOrder=library.FavoritePageOrder;
        var favorites=ShowsFavorites && !filtering
            ? pages.Where(n=>n.IsPinned && !Excluded.Contains(n.Id)).OrderBy(n=>favoriteOrder.IndexOf(n.Id) is var i and >= 0 ? i : int.MaxValue).ToList() : [];
        if(favorites.Count>0 || ShowsFavorites && !filtering && ShowsFavoritesDropZone)
        {
            var title=LocalizationService.GetString("Favorites");
            if(!_favoriteCache.TryGetValue(FavoritesId,out var header) || header.Page.Title!=title) _favoriteCache[FavoritesId]=header=new Row(new NoteDocument { Id=FavoritesId,Title=title });
            var open=!_collapsedGroups.Contains(FavoritesId);
            header.Update(0,open,favorites.Count,false,true,()=>"",null,false,false,true); result.Add(header);
            if(open) foreach(var page in favorites)
            {
                if(!_favoriteCache.TryGetValue(page.Id,out var row)) _favoriteCache[page.Id]=row=new Row(page);
                row.Update(0,false,0,page.Id==CurrentId,false,()=>string.Join(" / ",index.AncestorTail(page.Id).Select(n=>n.Title)),null,false,true);
                result.Add(row);
            }
        }
        foreach(var id in _favoriteCache.Keys.Where(id=>id!=FavoritesId && !favorites.Any(f=>f.Id==id)).ToList()) _favoriteCache.Remove(id);
        var groups=library.NoteGroups.Select(g=>(Id:(Guid?)g.GroupId,Name:g.Name,Brush:(System.Windows.Media.Brush?)g.BackgroundBrush)).ToList();
        groups.Add((null,LocalizationService.GetString("UngroupedItems"),null));
        var rootsByGroup=pages.Where(n=>n.ParentNoteId is null).ToLookup(n=>n.GroupId);
        foreach(var group in groups)
        {
            var roots=rootsByGroup[group.Id].Where(n=>!Excluded.Contains(n.Id) && (!filtering||visible.Contains(n.Id))).ToList();
            if(roots.Count==0) continue;
            var groupId=group.Id??Guid.Empty; var expanded=filtering||!_collapsedGroups.Contains(groupId);
            Add(new NoteDocument { Id=groupId,Title=group.Name,GroupId=group.Id },0,expanded,roots.Count,true,group.Brush);
            if(!expanded) continue;
            var pending=new Stack<(NoteDocument,int)>(roots.AsEnumerable().Reverse().Select(n=>(n,0)));
            while(pending.TryPop(out var item))
            {
                var (page,depth)=item; if(Excluded.Contains(page.Id)||filtering&&!visible.Contains(page.Id)) continue;
                var open=filtering||library.ExpandedNotePages.Contains(page.Id);
                Add(page,depth,open,children.GetValueOrDefault(page.Id)?.Count??0,false);
                if(open&&children.TryGetValue(page.Id,out var list)) foreach(var child in list.AsEnumerable().Reverse()) pending.Push((child,depth+1));
            }
        }
        int prefix=0; while(prefix<Rows.Count&&prefix<result.Count&&ReferenceEquals(Rows[prefix],result[prefix])) prefix++;
        int suffix=0; while(suffix<Rows.Count-prefix&&suffix<result.Count-prefix&&ReferenceEquals(Rows[Rows.Count-1-suffix],result[result.Count-1-suffix])) suffix++;
        var remove=Rows.Count-prefix-suffix; var add=result.Count-prefix-suffix;
        if(remove+add>256) { Rows.Clear(); Rows.AddRange(result); }
        else { for(int i=0;i<remove;i++) Rows.RemoveAt(prefix); for(int i=0;i<add;i++) Rows.Insert(prefix+i,result[prefix+i]); }
        foreach(var id in _cache.Keys.Where(id=>!index.Notes.ContainsKey(id)&&!groups.Any(g=>(g.Id??Guid.Empty)==id)).ToList()) _cache.Remove(id);
        _selected.IntersectWith(index.Notes.Keys); Changed?.Invoke();
    }
    public bool IsActive { get; private set; }
    public bool CanSelect => true;
    public int Count=>_selected.Count;
    // A page listed again in Favorites is one page: choosing counts and spans its tree row.
    public int TotalCount=>Rows.Count(r=>!r.IsGroup && !r.IsFavorite);
    public string StatusText=>Count.ToString();
    public event Action? Changed;
    public bool Contains(Guid id)=>_selected.Contains(id);
    public void Begin(Guid? initial=null) { IsActive=true;if(initial is Guid id)_selected.Add(id);Changed?.Invoke(); }
    public void Toggle(Guid id,bool range=false,bool additive=false) { if(!library.PageHierarchy().Notes.ContainsKey(id))return; if(range && _anchor is Guid anchor) { var ids=Rows.Where(r=>!r.IsGroup && !r.IsFavorite).Select(r=>r.Page.Id).ToList();var a=ids.IndexOf(anchor);var b=ids.IndexOf(id);if(a>=0&&b>=0){if(!additive)_selected.Clear();_selected.UnionWith(ids.Skip(Math.Min(a,b)).Take(Math.Abs(a-b)+1));} } else { if(!_selected.Add(id))_selected.Remove(id);_anchor=id; } Changed?.Invoke(); }
    public void SelectAll() { IsActive=true;_selected.UnionWith(Rows.Where(r=>!r.IsGroup && !r.IsFavorite).Select(r=>r.Page.Id));Changed?.Invoke(); }
    public void Clear() { _selected.Clear();Changed?.Invoke(); }
    public void End() { IsActive=false;Clear(); }
}
