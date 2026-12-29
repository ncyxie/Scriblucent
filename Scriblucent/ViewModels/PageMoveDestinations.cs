using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>A place pages can be moved to: a group's top level, or under a page; or a document to
/// choose. Compared by identity (the list keeps track of the one reached by it).</summary>
internal sealed class PageMoveDestination(Guid? parent, Guid? group, string title, string path, string? icon, string? groupColor, bool isGroup, bool flat = false)
{
    public Guid? Parent { get; } = parent;
    /// <summary>What the document is, where any may be chosen.</summary>
    public EditorDocumentKind Kind { get; init; }
    public Guid? Group { get; } = group;
    public string Title { get; } = title;
    /// <summary>The way down to it: its group and the pages above it.</summary>
    public string Path { get; } = path;
    public string? Icon { get; } = icon;
    public string? GroupColor { get; } = groupColor;
    public bool IsGroup { get; } = isGroup;
    /// <summary>A group whose documents stand only in it: there is no "top level" to speak of.</summary>
    public bool IsFlat { get; } = flat;

    /// <summary>The same document, saying that it was found by what is in it.</summary>
    internal PageMoveDestination FoundInside() => new(Parent, Group, Title, Path + " · " + LocalizationService.GetString("GoToFoundInside"), Icon, GroupColor, IsGroup, IsFlat) { Kind = Kind };

    /// <summary>The path and title as one line: "Biology / Cell biology / Organelles".</summary>
    public string FullPath { get; } = path.Length == 0 ? title : path + PageMoveDestinations.PathSeparator + title;

    // Lowered once, on the first search: each keystroke then compares plainly (a culture-aware,
    // any-case comparison over twenty thousand paths cost a keystroke ~90 ms).
    private string? _foldedPath, _foldedTitle;
    internal string FoldedPath => _foldedPath ??= FullPath.ToLower(System.Globalization.CultureInfo.CurrentCulture);
    internal string FoldedTitle => _foldedTitle ??= Title.ToLower(System.Globalization.CultureInfo.CurrentCulture);
}

/// <summary>Where pages may go when moved (the Move dialog's list): each group's top level, then
/// that group's pages in the tree's order, each with the way down to it. Never the moved pages or
/// their subpages, and never where they already are.</summary>
internal static class PageMoveDestinations
{
    internal const string PathSeparator = " / ";

    internal static IReadOnlyList<PageMoveDestination> For(IPageTreeSource source, IReadOnlyCollection<Guid> moving)
    {
        var index = source.PageHierarchy();
        var chosen = moving.ToHashSet();
        // The pages that move (a chosen page under another chosen one goes with it).
        var roots = chosen.Where(id => index.Notes.ContainsKey(id) && !index.Ancestors(id).Any(a => chosen.Contains(a.Id))).ToList();
        if (roots.Count == 0) return [];
        var excluded = roots.SelectMany(index.Branch).Select(n => n.Id).ToHashSet();
        // Where they are now, if they are all in one place: moving there would change nothing.
        var places = roots.Select(id => (index.Notes[id].ParentNoteId is Guid p && index.Notes.ContainsKey(p) ? p : (Guid?)null, index.Notes[id].GroupId)).Distinct().ToList();
        var (hereParent, hereGroup) = places.Count == 1 ? places[0] : default;
        var samePlace = places.Count == 1;
        return Walk(source, excluded,
            group => !(samePlace && hereParent is null && hereGroup == group),
            page => !(samePlace && hereParent == page));
    }

    /// <summary>Every note, to choose one of them.</summary>
    internal static IReadOnlyList<PageMoveDestination> Notes(IPageTreeSource source, Guid? except) => Walk(source, [], _ => false, page => page != except);

    /// <summary>Every document of every kind, the one changed last first.</summary>
    internal static IReadOnlyList<PageMoveDestination> Documents(MainViewModel vm)
    {
        var pages = vm.Notes.PageHierarchy().Notes;
        var all = Walk(vm.Notes, [], _ => false, _ => true).Select(page => (page, pages[page.Parent!.Value].LastModified)).ToList();
        foreach (var library in vm.Libraries.Where(library => !library.Nests))
        {
            var groups = library.PageGroups();
            var names = groups.Where(group => group.Id is not null).ToDictionary(group => group.Id!.Value, group => group.Name);
            var ungrouped = groups[^1].Name;
            var icon = library.Kind.Icon().ToString();
            all.AddRange(library.Items.Select(item => item.Document).Select(document => (new PageMoveDestination(document.Id, document.GroupId, document.Title,
                document.GroupId is Guid group ? names.GetValueOrDefault(group, ungrouped) : ungrouped, icon, null, false) { Kind = library.Kind }, document.LastModified)));
        }
        return [.. all.OrderByDescending(document => document.LastModified).Select(document => document.Item1)];
    }

    // The groups in their order, under each its pages as the tree shows them.
    private static List<PageMoveDestination> Walk(IPageTreeSource source, HashSet<Guid> excluded, Func<Guid?, bool> takesGroup, Func<Guid, bool> takesPage)
    {
        var index = source.PageHierarchy();
        var order = source.PageSiblingOrder();
        var children = new Dictionary<Guid, List<NoteDocument>>();
        var tops = new Dictionary<Guid, List<NoteDocument>>();
        foreach (var page in index.Notes.Values)
        {
            if (excluded.Contains(page.Id)) continue;
            var list = page.ParentNoteId is Guid parent && index.Notes.ContainsKey(parent)
                ? Bucket(children, parent) : Bucket(tops, page.GroupId ?? Guid.Empty);
            list.Add(page);
        }

        var result = new List<PageMoveDestination>();
        var pending = new Stack<(NoteDocument Page, string Path)>();
        foreach (var group in source.PageGroups())
        {
            if (takesGroup(group.Id))
                result.Add(new PageMoveDestination(null, group.Id, group.Name, "", null, group.Color, true));
            if (!tops.TryGetValue(group.Id ?? Guid.Empty, out var top)) continue;
            top.Sort(order);
            for (var i = top.Count - 1; i >= 0; i--) pending.Push((top[i], group.Name));
            while (pending.TryPop(out var next))
            {
                var page = next.Page;
                if (takesPage(page.Id))
                    result.Add(new PageMoveDestination(page.Id, page.GroupId, page.Title, next.Path, page.Icon, null, false));
                if (!children.TryGetValue(page.Id, out var under)) continue;
                under.Sort(order);
                var path = next.Path + PathSeparator + page.Title;
                for (var i = under.Count - 1; i >= 0; i--) pending.Push((under[i], path));
            }
        }
        return result;
    }

    /// <summary>Where flashcards, quizzes or mind maps may go: their groups, and out of them.</summary>
    internal static IReadOnlyList<PageMoveDestination> Groups(ITreeSource source, IReadOnlyCollection<Guid> moving)
    {
        var index = source.TreeIndex();
        var here = moving.Select(index.Find).OfType<Services.ITreeItem>().Select(item => item.GroupId).Distinct().ToList();
        return here.Count == 0 ? [] : [.. source.PageGroups().Where(group => here.Count > 1 || here[0] != group.Id)
            .Select(group => new PageMoveDestination(null, group.Id, group.Name, "", null, group.Color, true, flat: true))];
    }

    /// <summary>The destinations whose title or path holds every word of the query (any case), in
    /// list order; those whose own title matches come first.</summary>
    internal static IReadOnlyList<PageMoveDestination> Search(IReadOnlyList<PageMoveDestination> all, string query)
    {
        var words = query.ToLower(System.Globalization.CultureInfo.CurrentCulture).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return all;
        var byTitle = new List<PageMoveDestination>();
        var byPath = new List<PageMoveDestination>();
        foreach (var place in all)
        {
            var path = place.FoldedPath;
            var every = true;
            foreach (var word in words) if (!path.Contains(word, StringComparison.Ordinal)) { every = false; break; }
            if (!every) continue;
            var title = place.FoldedTitle;
            var inTitle = false;
            foreach (var word in words) if (title.Contains(word, StringComparison.Ordinal)) { inTitle = true; break; }
            (inTitle ? byTitle : byPath).Add(place);
        }
        byTitle.AddRange(byPath);
        return byTitle;
    }

    private static List<NoteDocument> Bucket(Dictionary<Guid, List<NoteDocument>> buckets, Guid key)
    {
        if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = [];
        return list;
    }
}
