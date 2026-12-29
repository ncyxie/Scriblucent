using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests.LibraryRecords;

/// <summary>
/// Writes down what a library shows, saves, animates and tells its screens after each thing done to
/// it, and holds it against what was written down before (TestData/Library). To write them anew,
/// when a difference is meant: set SCRIBLUCENT_RECORD to that folder, and read what changed.
/// </summary>
internal sealed partial class LibraryRecorder : IDisposable
{
    private static readonly string? Into = Environment.GetEnvironmentVariable("SCRIBLUCENT_RECORD");
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly LibraryHand _hand;
    private readonly string _path;
    private readonly PageTreeModel _tree;
    private readonly StringBuilder _text = new();
    private readonly Dictionary<string, string> _last = [];
    private readonly Dictionary<string, string> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTime _began = DateTime.UtcNow.AddSeconds(-1);
    private readonly Dictionary<(object, string), string> _heard = [];
    private readonly HashSet<object> _followed = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _motion = [];
    private bool _panelTold;

    internal LibraryRecorder(LibraryHand hand, string folder, bool moving)
    {
        _hand = hand; _path = Path.Combine(folder, hand.FileName);
        if (moving) hand.Vm.MotionHost = new Motion(_motion, Name);
        _tree = new PageTreeModel(hand.Vm.LibraryOf(hand.Kind)); _tree.Attach();
        _tree.Invalidated += () => _panelTold = true;
        foreach (var (_, owner, name) in hand.Shown()) Follow(owner, [name]);
    }

    public void Dispose() => _tree.Detach();

    // ---- Written down after each step -------------------------------------------------------------

    internal void Step(string what, Action act)
    {
        _text.Append("\n== ").AppendLine(what);
        Act(act);
        See();
    }

    /// <summary>Done, and written: saving is on another thread, and what cannot be saved is told and put back.</summary>
    private void Act(Action act)
    {
        var told = false; void Tell(object? sender, string message) => told = true;
        _hand.Vm.SaveFailed += Tell;
        try { act(); if (!_quick) Assert.True(_hand.Vm.FinishSaving(TimeSpan.FromSeconds(8))); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Normal); }
        finally { _hand.Vm.SaveFailed -= Tell; }
        if (told) _text.AppendLine("   not saved, and said so"); else if (_answer is not null) _text.AppendLine("   answered " + _answer);
        _answer = null;
    }
    private string? _answer;
    private bool _quick;

    /// <summary>One whose save is left to the pause after it.</summary>
    internal void Quick(string what, Action act) { _quick = true; try { Step(what, act); } finally { _quick = false; } }

    internal void Step(string what, Func<object?> act) => Step(what, () => { _answer = Plain(act()); });

    /// <summary>After the pauses the app leaves before it tidies up.</summary>
    internal void Rest(Func<bool>? until = null)
    {
        _text.AppendLine("\n== a pause");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 420 || _hand.Vm.IsSaving || until?.Invoke() == false)
        {
            Assert.True(clock.ElapsedMilliseconds < 8000, $"Never came to rest: ready {_hand.Vm.IsActiveDashboardReady}, saving {_hand.Vm.IsSaving}, {string.Join(", ", _hand.Vm.Libraries.Select(l => $"{l.Kind} {l.IsReady} {l.LoadFailed} {l.IsSaving}"))}");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle); Thread.Sleep(5);
        }
        See();
    }

    private void See()
    {
        var vm = _hand.Vm;
        Line("items", Titles(_hand.InOrder));
        Line("groups", string.Join("  ", _hand.Groups.Cast<object>().Select(g =>
            $"{LibraryHand.Of<string>(g, "Name")} {LibraryHand.Of<string>(g, "BackgroundColor")} ({Titles(_hand.InGroup(g))})")));
        Line("ungrouped", Titles(_hand.Ungrouped));
        Line("recent", Titles(_hand.Recent));
        Line("trash", Titles(_hand.Trash));
        Line("trash panel", string.Join(" | ", vm.TrashedItems.Cast<TrashItemViewModel>().Select(t => t.Title)));
        Line("tags", string.Join(", ", _hand.Tags.Select(t => (t.IsSelected ? "+" : "") + t.Tag)));
        Line("sorts", string.Join(", ", _hand.Sorts.Where(s => s.IsSelected).Select(s => s.Key)));
        Line("chosen", string.Join(", ", _hand.InOrder.Where(i => LibraryHand.Of<bool>(i, "IsSelectedInMassSelect")).Select(LibraryHand.Title)));
        Line("calendar", string.Join(" | ", ((IEnumerable<CalendarScheduledItemViewModel>)typeof(CalendarPlannerViewModel).GetField("_index", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(vm.CalendarPlanner)!).Select(c => $"{c.ScheduledAt:yyyy-MM-dd} {c.Title}: {c.ScheduleNote}")));
        foreach (var (label, owner, name) in _hand.Shown()) Line(label, Plain(Read(owner, name)));

        Line("told the panel", _panelTold ? "yes" : "no", always: _panelTold); _panelTold = false;
        _tree.Refresh();
        Line("panel", string.Join(" | ", _tree.Rows.Select(r => r.Kind + ":" + r.Title)));
        Line("saved", File.Exists(_path) ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Name(File.ReadAllText(_path)))))[..8] : "no file");
        if (_motion.Count > 0) { _text.AppendLine("   motion: " + string.Join("; ", _motion)); _motion.Clear(); }

        foreach (var item in _hand.Items.Cast<object>().Concat(_hand.Trash.Cast<object>()).Concat(_hand.Groups.Cast<object>()))
            Follow((INotifyPropertyChanged)item, item.GetType().GetProperties().Where(p => p.PropertyType.IsValueType || p.PropertyType == typeof(string)).Select(p => p.Name));
        var unheard = _heard.Where(h => Plain(Read(h.Key.Item1, h.Key.Item2)) != h.Value).Select(h =>
            (_hand.Shown().FirstOrDefault(s => ReferenceEquals(s.Owner, h.Key.Item1) && s.Name == h.Key.Item2) is { Label: { } label } ? label : Plain(Read(h.Key.Item1, h.Key.Item1.GetType().GetProperty("Title") is null ? "Name" : "Title")) + "." + h.Key.Item2)).Order(StringComparer.Ordinal).ToArray();
        Line("changed unheard", string.Join(", ", unheard));
    }

    private void Line(string label, string value, bool always = false)
    {
        if (!always && _last.TryGetValue(label, out var last) && last == value) return;
        if (!always) _last[label] = value;
        _text.AppendLine($"   {label}: {value}");
    }

    private static object? Read(object owner, string name)
        => owner.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(owner);
    private string Plain(object? value) => Name(value switch { null => "nothing", bool yes => yes ? "yes" : "no", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value.ToString() ?? "" });
    private static string Titles(IEnumerable items) => string.Join(" | ", items.Cast<object>().Select(i => (LibraryHand.Of<bool>(i, "IsPinned") ? "*" : "") + LibraryHand.Title(i)));

    /// <summary>Keeps the value a screen would show: what it was when the owner last spoke of it.</summary>
    private void Follow(INotifyPropertyChanged owner, IEnumerable<string> names)
    {
        var fresh = names.Where(n => !_heard.ContainsKey((owner, n))).ToArray();
        foreach (var name in fresh) _heard[(owner, name)] = Plain(Read(owner, name));
        if (!_followed.Add(owner)) return;
        owner.PropertyChanged += (_, e) =>
        {
            foreach (var key in _heard.Keys.Where(k => ReferenceEquals(k.Item1, owner) && (string.IsNullOrEmpty(e.PropertyName) || k.Item2 == e.PropertyName)).ToArray())
                _heard[key] = Plain(Read(key.Item1, key.Item2));
        };
    }

    // ---- The file, and what differs from run to run ---------------------------------------------------

    [GeneratedRegex(@"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")] private static partial Regex Ids();
    [GeneratedRegex(@"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|[+-]\d\d:\d\d)?")] private static partial Regex Dates();

    /// <summary>A known card of an old file comes due six days after the day it is opened. The records were
    /// made on 19 December 2026 and hold that day's date; any other day's is written as it.</summary>
    private const string SixDaysOnWhenRecorded = "2026-12-25T00:00:00+02:00";

    /// <summary>Ids by the order they first appear in, and dates of today as "now".</summary>
    private string Name(string text)
    {
        text = Ids().Replace(text, m => _ids.TryGetValue(m.Value, out var known) ? known : _ids[m.Value] = "#" + (_ids.Count + 1));
        return Dates().Replace(text, m => DateTime.Parse(m.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) is var at
            && Math.Abs((at.ToUniversalTime() - _began).TotalDays) < 1 ? "now"
            : at.ToLocalTime() == DateTime.Now.Date.AddDays(6) ? SixDaysOnWhenRecorded : m.Value);
    }

    /// <summary>The file with each document, group and id on a line of its own.</summary>
    internal static string ByDocument(string json)
    {
        var text = new StringBuilder();
        void Lines(JsonElement list)
        {
            text.AppendLine(list.GetArrayLength().ToString(CultureInfo.InvariantCulture));
            foreach (var one in list.EnumerateArray()) text.Append("  ").AppendLine(JsonSerializer.Serialize(one, Readable));
        }
        var file = JsonSerializer.Deserialize<JsonElement>(json);
        if (file.ValueKind == JsonValueKind.Array) Lines(file);
        else foreach (var part in file.EnumerateObject())
        {
            text.Append(part.Name).Append(": ");
            if (part.Value.ValueKind == JsonValueKind.Array) Lines(part.Value); else text.AppendLine(JsonSerializer.Serialize(part.Value, Readable));
        }
        return text.ToString().TrimEnd();
    }
    internal void File_() => _text.AppendLine("\n== the file").AppendLine(Name(ByDocument(File.ReadAllText(_path))));

    /// <summary>What the settings keep of this library.</summary>
    internal void Settings(string stem)
    {
        _text.AppendLine("\n== the settings");
        var settings = AppSettingsService.Load();
        foreach (var property in typeof(AppSettings).GetProperties().Where(p => p.Name.Contains(stem, StringComparison.Ordinal)).OrderBy(p => p.Name, StringComparer.Ordinal))
            _text.AppendLine($"   {property.Name}: {Name(JsonSerializer.Serialize(property.GetValue(settings)))}");
    }

    internal void Holds(string name)
    {
        var text = _text.ToString().ReplaceLineEndings("\n").TrimStart();
        if (Into is not null) { Directory.CreateDirectory(Into); File.WriteAllText(Path.Combine(Into, name + ".txt"), text); return; }
        var was = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Library", name + ".txt")).ReplaceLineEndings("\n");
        if (was == text) return;
        string[] before = was.Split('\n'), now = text.Split('\n');
        var at = Enumerable.Range(0, Math.Min(before.Length, now.Length)).FirstOrDefault(i => before[i] != now[i], Math.Min(before.Length, now.Length));
        var step = before.Take(at + 1).LastOrDefault(l => l.StartsWith("== ")) ?? "";
        var got = Path.Combine(Path.GetTempPath(), $"scriblucent-record-{name}.txt"); File.WriteAllText(got, text);
        Assert.Fail($"{name}, line {at + 1}, {step}\n was: {before.ElementAtOrDefault(at)}\n now: {now.ElementAtOrDefault(at)}\n All of it: {got}");
    }

    /// <summary>Cards that get out of the way at once, and say what was asked of them.</summary>
    private sealed class Motion(List<string> log, Func<string, string> name) : IDashboardMotionHost
    {
        private string Of(params IEnumerable<Guid> ids) => string.Join(",", ids.Select(id => name(id.ToString())));
        public void PrepareMutation(DashboardMotionScope scope) => log.Add("prepare");
        public void PrepareItemAdd(DashboardMotionScope scope, Guid itemId) => log.Add("prepare " + Of(itemId));
        public void CompleteItemAdd(DashboardMotionScope scope, Guid itemId, bool deferCardEnter = false) => log.Add("enter " + Of(itemId) + (deferCardEnter ? " later" : ""));
        public void BeginBatchMutation(DashboardMotionScope scope) => log.Add("begin several");
        public void RegisterBatchItemAdd(DashboardMotionScope scope, Guid itemId) => log.Add("one of several " + Of(itemId));
        public void CompleteBatchAdd(DashboardMotionScope scope, IReadOnlyList<Guid> itemIds, Action? afterMotion = null) { log.Add("enter several " + Of(itemIds)); afterMotion?.Invoke(); }
        public void CompleteMutation(DashboardMotionScope scope, Action? afterMotion = null) { log.Add("settle"); afterMotion?.Invoke(); }
        public void RequestItemMove(DashboardMotionScope scope, Guid itemId, Action commitMove, Action? afterMotion = null) { log.Add("move " + Of(itemId)); commitMove(); afterMotion?.Invoke(); }
        public void RequestItemMoveBatch(DashboardMotionScope scope, IReadOnlyList<Guid> itemIds, Action commitMove, Action? afterMotion = null) { log.Add("move several " + Of(itemIds)); commitMove(); afterMotion?.Invoke(); }
        public void RequestDelete(DashboardMotionScope scope, Guid itemId, Action commitDelete, Action? afterMotion = null) { log.Add("leave " + Of(itemId)); commitDelete(); afterMotion?.Invoke(); }
        public void RequestDeleteBatch(DashboardMotionScope scope, IReadOnlyList<Guid> itemIds, Action commitDelete, Action? afterMotion = null) { log.Add("leave several " + Of(itemIds)); commitDelete(); afterMotion?.Invoke(); }
        public void PlayDashboardContentReveal(DashboardMotionScope scope) => log.Add("reveal " + scope);
        public void RequestGroupRemovals(DashboardMotionScope scope, IReadOnlyList<Guid> groupIds, Action commitSync) { log.Add("groups leave " + Of(groupIds)); commitSync(); }
        public void ScheduleGroupCardEnter(DashboardMotionScope scope, Guid groupId) => log.Add("group enters " + Of(groupId));
    }
}

/// <summary>Documents with something in every field, the same each time: what a copy, an edit or a
/// save leaves out then shows.</summary>
internal sealed class Filled(int seed)
{
    private int _next;

    internal object Make(Type type, string title, Action<object>? change = null)
    {
        var made = Fill(type, 0)!;
        Set(made, "Title", title); Set(made, "IsDeleted", false); Set(made, "DeletedAt", null); Set(made, "GroupId", null); Set(made, "IsPinned", false);
        Set(made, "CreatedAt", new DateTime(2024, 1, 1 + seed % 27, 8, 0, 0, DateTimeKind.Utc)); Set(made, "LastModified", new DateTime(2024, 3, 1 + seed % 27, 9, 0, 0));
        if (made is NoteDocument note)
            // Plain text on no page, its pictures and files none: those are files of their own (NoteTextStoreTests).
            (note.ParentNoteId, note.ContentFormat, note.CardPreview, note.Images, note.Attachments, note.EditHistory, note.ImportOrigin, note.Icon, note.ScheduledAt) = (null, null, null, [], [], [], null, null, null);
        change?.Invoke(made);
        return made;
    }

    internal static void Set(object owner, string name, object? value) => owner.GetType().GetProperty(name)!.SetValue(owner, value);

    private object? Fill(Type type, int depth, string name = "")
    {
        var n = ++_next;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return $" {name} {seed}.{n} ";
        if (type == typeof(bool)) return true;
        if (type == typeof(Guid)) return new Guid(seed, (short)n, 0, [0, 0, 0, 0, 0, 0, 0, 1]);
        if (type == typeof(DateTime)) return new DateTime(2024, 5, 1 + n % 27, seed % 24, 0, 0);
        if (type == typeof(TimeSpan)) return TimeSpan.FromSeconds(n);
        if (type.IsEnum) return Enum.GetValues(type).GetValue(n % Enum.GetValues(type).Length);
        if (type.IsPrimitive) return Convert.ChangeType(1 + n % 5, type, CultureInfo.InvariantCulture);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (IList)Activator.CreateInstance(type)!; var of = type.GetGenericArguments()[0];
            for (var i = 0; i < 2 && depth < 4; i++) list.Add(Fill(of, depth + 1, name));
            return list;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            var map = (IDictionary)Activator.CreateInstance(type)!; var of = type.GetGenericArguments();
            for (var i = 0; i < 2; i++) map[Fill(of[0], depth + 1, name)!] = Fill(of[1], depth + 1, name);
            return map;
        }
        var made = Activator.CreateInstance(type)!;
        // What came after the records were made has tests of its own (StudyNewsTests, PastResultsTests).
        foreach (var property in type.GetProperties().Where(p => p.CanWrite && p.Name is not ("NoteSeen" or "IsOffered" or "Answers" or "Ungraded"))) property.SetValue(made, Fill(property.PropertyType, depth + 1, property.Name));
        return made;
    }
}
