using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

[Collection("Layout reveal")]
public class ManualOrderingTests
{
    [Fact]
    public void Block_insertion_uses_full_order_and_retains_hidden_items_and_block_order()
    {
        string[] original = ["a", "hidden1", "b", "hidden2", "c", "d"];
        Assert.Equal(["hidden1", "hidden2", "c", "a", "b", "d"], ItemOrdering.Move(original, new HashSet<string> { "b", "a" }, "c", true));
        Assert.Equal(["d", "a", "hidden1", "b", "hidden2", "c"], ItemOrdering.Move(original, new HashSet<string> { "d" }, "a", false));
        Assert.Equal(original, ItemOrdering.Move(original, new HashSet<string> { "a" }, "hidden1", false));
        Assert.Equal(original, ItemOrdering.Move(original, new HashSet<string> { "a" }, "a", true));
        Assert.Equal(original, ItemOrdering.Move(original, new HashSet<string> { "missing" }, "a", true));
    }
    [Fact]
    public void Reconciliation_keeps_restorable_positions_prepends_batches_and_prunes_permanent_deletions()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var state = new ManualItemOrder(); state.Set([ids[0], ids[1], ids[2], ids[0], Guid.Empty]);
        state.Reconcile([ids[0], ids[2], ids[3], ids[4], ids[1]]); // id 1 is in trash, and remains restorable.
        Assert.Equal([ids[3], ids[4], ids[0], ids[1], ids[2]], state.Ids);
        state.Reconcile([ids[0], ids[2], ids[3], ids[4]]);
        Assert.Equal([ids[3], ids[4], ids[0], ids[2]], state.Ids);
        Assert.True(state.Move(new HashSet<Guid> { ids[2] }, ids[3], false));
        Assert.Equal(0, state.Position(ids[2]));
        var restored = new ManualItemOrder(); restored.Set(JsonSerializer.Deserialize<List<Guid>>(JsonSerializer.Serialize(state.Ids)));
        Assert.Equal(state.Ids, restored.Ids);
    }
    [Theory]
    [InlineData(DashboardMotionScope.Notes)] [InlineData(DashboardMotionScope.Flashcards)]
    [InlineData(DashboardMotionScope.MindMaps)] [InlineData(DashboardMotionScope.Quizzes)]
    public void Dashboard_moves_activate_manual_persist_and_keep_pin_and_group_boundaries(DashboardMotionScope scope) => Sta(() =>
    {
        using var fixture = new OrderingFixture(); var model = fixture.Model;
        object Create(int number, Guid? group = null, bool pinned = false)
            => model.Put(LibraryKit.Item(scope.Kind(), number.ToString(), group, pinned, new DateTime(2026, 1, 1).AddDays(number)));
        var library = model.LibraryOf(scope.Kind());
        string SortKey() => library.SortKey;
        static DateTime Modified(object item) => ((ILibraryItem)item).Document.LastModified;
        var a = Create(1); var b = Create(2); var c = Create(3); var pin = Create(4, pinned: true);
        var dates = model.Cards(scope.Kind()).ToDictionary(item => ((ILibraryItem)item).Document.Id,
            item => Modified(item));
        Assert.False(model.TryReorderDashboard([a], pin, false));
        Assert.NotEqual(SortKeys.SortManual, SortKey());
        Assert.False(model.TryReorderDashboard([a], b, true)); // Already adjacent in date-descending order.
        Assert.NotEqual(SortKeys.SortManual, SortKey());
        Assert.True(model.TryReorderDashboard([a], c, false));
        Assert.Equal(SortKeys.SortManual, SortKey());
        IEnumerable<object> View() => scope switch { DashboardMotionScope.Flashcards => model.FlashcardSets.View.Cast<object>(),
            DashboardMotionScope.MindMaps => model.MindMaps.View.Cast<object>(), DashboardMotionScope.Quizzes => model.Quizzes.View.Cast<object>(), _ => model.Notes.View.Cast<object>() };
        Assert.Equal(new[] { pin, a, c, b }, View());
        foreach (var item in model.Cards(scope.Kind()))
        {
            var entry = ((ILibraryItem)item).Document;
            var date = Modified(item);
            Assert.Equal(dates[entry.Id], date);
        }
        // Switch away and back: manual metadata survives automatic sorting.
        void Sort(string key) => library.SortKey = key;
        Sort("title-asc"); Sort(SortKeys.SortManual);
        Assert.Equal(new[] { pin, a, c, b }, View());
        var fresh = Create(7);
        Assert.Same(fresh, View().ElementAt(1));
        object Duplicate(object source)
        {
            var previous = model.Cards(scope.Kind()).ToHashSet();
            library.DuplicateItems([((ILibraryItem)source).Document.Id]);
            return model.Cards(scope.Kind()).Single(item => !previous.Contains(item));
        }
        var copy = Duplicate(a);
        var arranged = View().ToArray();
        Assert.Same(copy, arranged[Array.IndexOf(arranged, a) + 1]);
        var pinCopy = Duplicate(pin);
        Assert.True(((ILibraryItem)pinCopy).IsPinned);
        Assert.Same(pinCopy, View().ElementAt(1));
        var group = Guid.NewGuid(); var g1 = Create(5, group); var g2 = Create(6, group);
        Assert.True(model.TryReorderDashboard([b, c], g1, false));
        Assert.Equal(group, ((ILibraryItem)b).Document.GroupId);
        Assert.Equal(group, ((ILibraryItem)c).Document.GroupId);
        // Of several groups, a favorite among them: all join; the favorite keeps standing first and in its own order.
        var other = Guid.NewGuid(); var o1 = Create(8, other); var o2 = Create(9, other); var o3 = Create(10, other, pinned: true); var o4 = Create(11, other);
        var stamp = Modified(o3);
        Assert.False(model.TryReorderDashboard([pin], a, false));
        Assert.True(model.TryReorderDashboard([o1, a, o3], g2, true));
        Assert.Equal([group, group, group], new[] { o1, a, o3 }.Select(item => ((ILibraryItem)item).Document.GroupId!.Value));
        Assert.Equal([other, other], new[] { o2, o4 }.Select(item => ((ILibraryItem)item).Document.GroupId!.Value));
        var joined = library.Groups.Single(shown => shown.GroupId == group).Items.Cast<object>().ToList();
        Assert.Same(o3, joined[0]); Assert.Equal(joined.IndexOf(g2) + 1, Math.Min(joined.IndexOf(o1), joined.IndexOf(a))); Assert.Equal(stamp, Modified(o3));
        Assert.True(library.MoveToGroup([(ILibraryItem)o1, (ILibraryItem)o2, (ILibraryItem)o3], null)); Assert.False(library.MoveToGroup([(ILibraryItem)o1], null));
        Assert.All(new[] { o1, o2, o3, o4 }, item => Assert.Null(((ILibraryItem)item).Document.GroupId));
        Assert.True(library.MoveToGroup([(ILibraryItem)a], null)); Assert.True(model.TryReorderDashboard([a], c, false)); Assert.True(library.MoveToGroup([(ILibraryItem)a], null));
        fixture.FlushNotes();
        var file = scope switch { DashboardMotionScope.Flashcards => "flashcard-sets.json", DashboardMotionScope.MindMaps => "mind-maps.json", DashboardMotionScope.Quizzes => "quizzes.json", _ => "notes.json" };
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Documents, file)));
        var saved = json.RootElement.GetProperty("ManualOrder").EnumerateArray().Select(item => item.GetGuid()).ToArray();
        Assert.True(Array.IndexOf(saved, ((ILibraryItem)c).Document.Id) < Array.IndexOf(saved, ((ILibraryItem)b).Document.Id));
        Assert.Contains(((ILibraryItem)g2).Document.Id, saved);
    });
    [Theory]
    [InlineData(EditorDocumentKind.Note)] [InlineData(EditorDocumentKind.Flashcards)] [InlineData(EditorDocumentKind.MindMap)] [InlineData(EditorDocumentKind.Quiz)]
    public void A_moved_group_is_a_step_of_its_own_and_keeps_its_place_through_others(EditorDocumentKind kind) => Sta(() =>
    {
        using var fixture = new OrderingFixture(); var model = fixture.Model; var library = model.LibraryOf(kind);
        var items = Enumerable.Range(1, 4).Select(i => model.Put(LibraryKit.Item(kind, i.ToString(), modified: new DateTime(2026, 1, i))).Document.Id).ToArray();
        DashboardGroups.Make(model, kind.Scope(), items[0], items[1]); DashboardGroups.Make(model, kind.Scope(), items[2], items[3]);
        Assert.True(library.RenameGroup(library.Groups[0], "One")); Assert.True(library.RenameGroup(library.Groups[1], "Two"));
        string Groups() => string.Join(" ", library.Groups.Select(group => group.Name));
        Assert.True(library.ReorderGroups(library.Groups[0], library.Groups[1], after: true)); Assert.Equal("Two One", Groups());
        Assert.True(library.Undo()); Assert.Equal("One Two", Groups());
        Assert.True(library.Redo()); Assert.Equal("Two One", Groups());
        // Another step taken back leaves the groups where they were put.
        Assert.True(library.RenameGroup(library.Groups[0], "Three")); Assert.True(library.Undo()); Assert.Equal("Two One", Groups());
    });
    private sealed class OrderingFixture : IDisposable
    {
        private readonly object? _cache;
        private readonly string? _settingsDirectory;
        private static readonly FieldInfo Cache = typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!;
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Scriblucent-manual-order-tests", Guid.NewGuid().ToString("N"));
        public string Documents => Path.Combine(Root, "documents");
        public MainViewModel Model { get; }
        public OrderingFixture()
        {
            AppSettingsService.Flush(); _cache = Cache.GetValue(null); _settingsDirectory = AppSettingsService.SettingsDirectoryOverride;
            AppSettingsService.SettingsDirectoryOverride = Path.Combine(Root, "settings");
            var settings = new AppSettings { EnableAiFeatures = false };
            Cache.SetValue(null, settings);
            Model = new MainViewModel(settings, false, false) { PersistenceDirectoryOverride = Documents };
        }
        public void FlushNotes() => Assert.True(Model.FinishSaving(TimeSpan.FromSeconds(8)));
        public void Dispose()
        {
            FlushNotes(); AppSettingsService.Flush(); AppSettingsService.SettingsDirectoryOverride = _settingsDirectory; Cache.SetValue(null, _cache);
            // Isolated evidence is deliberately retained under this test's unique temp directory.
        }
    }
    private static void Sta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); action(); } catch (Exception caught) { error = caught; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(40)));
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
