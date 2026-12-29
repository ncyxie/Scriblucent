using System.Diagnostics;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Threading;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>The notes' texts: in files of their own beside the library's, and searched in an index.</summary>
public sealed partial class NotesLibrary
{
    private string FolderOf(string name) => Path.Combine(_host.LibraryFolder, name);
    /// <summary>Where the notes' pictures and files are: in the library's own folder, like the texts.</summary>
    internal string MediaPath => Services.WebEditor.WebEditorHost.MediaDirectoryOverride ?? FolderOf("NotesMedia");

    // ---- Reading ---------------------------------------------------------------------------------------------

    /// <summary>Texts may leave notes.json: it holds none from before they had files, or it was copied first.</summary>
    private bool _textsMayMove = true;
    private bool _oldTextsMoving;

    private protected override LibraryFile<NoteDocument>? ReadFile(string folder)
    {
        if (base.ReadFile(folder) is not { } file) return null;
        var path = Path.Combine(folder, _kind.FileName);
        var notes = file.Items.Concat(file.Trash).Where(note => note is not null).ToList();
        var texts = Path.Combine(folder, NoteTextStore.TextFolderName);
        var history = Path.Combine(folder, NoteTextStore.HistoryFolderName);
        if (notes.Count > 0 && notes.All(note => note.Text.File is null)) SetForgottenTextsAside(new FileInfo(path).Length, texts, history);
        foreach (var note in notes)
        {
            note.Text.Folder = texts;
            foreach (var version in note.EditHistory ?? []) version.Text.Folder = history;
        }
        var oldTexts = NoteTextStore.Inside(notes).Count > 0;
        var oldHistory = NoteTextStore.HistoryInside(notes).Count > 0;
        if (oldTexts) NotePreviewService.KeepPreviewsOfTextsInside(notes);
        _textsMayMove = (!oldHistory || KeepBefore(path, "notes.before-history.json")) && (!oldTexts || KeepBefore(path, "notes.before-text.json"));
        _oldTextsMoving = (oldTexts || oldHistory) && _textsMayMove;
        return file with { Migrated = _oldTextsMoving };
    }

    /// <summary>There are texts, but no note names one: an app from before they had files saved the library and dropped
    /// their names. They would be cleared as unused; set aside, they are not lost.</summary>
    private static void SetForgottenTextsAside(long length, string texts, string history)
    {
        if (!Directory.Exists(texts) || !Directory.EnumerateFiles(texts).Any()) return;
        // Or their moving into files was cut short: the library is still as it was before, with all of them inside.
        if (new FileInfo(Path.Combine(Path.GetDirectoryName(texts)!, "notes.before-text.json")) is { Exists: true } before && before.Length == length) return;
        try
        {
            foreach (var folder in new[] { texts, history })
                if (Directory.Exists(folder)) LibraryBackup.Patiently(() => Directory.Move(folder, $"{folder} {DateTime.Now:yyyy-MM-dd HH.mm.ss}"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("NoteTextsAside", error); }
    }

    /// <summary>Copies the library once, as it was before its texts or its earlier versions got files.</summary>
    private static bool KeepBefore(string path, string name)
    {
        var copy = Path.Combine(Path.GetDirectoryName(path)!, name);
        try
        {
            if (File.Exists(copy)) return true;
            using var library = LibraryFiles.Open(path);
            if (library is null) return false;
            AtomicFileWriter.Write(copy, library.CopyTo);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append("NoteTextBackup", error);
            return false;
        }
    }

    /// <summary>All of it is in this library's own folder, a test's too.</summary>
    private protected override void ClearUnused(IReadOnlyList<string>? named)
    {
        var notes = AllDocuments();
        var texts = notes.Select(note => note.Text.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var versions = notes.SelectMany(note => note.EditHistory ?? []).Select(version => version.Text.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (textFolder, historyFolder, media) = (FolderOf(NoteTextStore.TextFolderName), FolderOf(NoteTextStore.HistoryFolderName), MediaPath);
        var used = (named ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IndexTexts();
        Task.Run(() =>
        {
            NoteTextStore.Sweep(textFolder, texts);
            NoteTextStore.Sweep(historyFolder, versions);
            _search?.Forget(texts);
            SweepMedia(media, used);
        });
    }

    /// <summary>At the next start, when the library without them is surely on the disk.</summary>
    private protected override void Sweep() { }

    /// <summary>Left by saves cut short, by notes gone for good and by what was not kept.</summary>
    private static void SweepMedia(string folder, HashSet<string> used)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (used.Contains(name) || NoteMediaStore.IsRetained(folder, name) || File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddHours(-1)) continue;
                try { File.Delete(file); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("NoteMediaSweep", error); }
    }

    // ---- Writing -----------------------------------------------------------------------------------------------

    /// <remarks>Quotation marks as two characters, not six: the web editor's notes are JSON
    /// themselves, and this file was twice as long as they are.</remarks>
    private static readonly JsonSerializerOptions TextOptions = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Whether the last write gave texts files of their own, and whether more are waiting for one.</summary>
    private (bool Moved, bool More) _texts;

    /// <summary>The notes copied, their texts shared: another thread makes the file of them.</summary>
    private protected override LibraryContent Capture(string path)
    {
        var (notes, trash) = (CopiesOf(_items), CopiesOf(_trash));
        var store = MakeStore(notes, trash);
        List<NoteDocument> all = [.. notes, .. trash];
        var (texts, versions) = _textsMayMove ? (NoteTextStore.Inside(all), NoteTextStore.HistoryInside(all)) : ([], []);
        var folder = _host.LibraryFolder;
        return new(path, stream => JsonSerializer.Serialize(stream, store, store.GetType(), TextOptions), () =>
        {
            // Of an old library's many some still wait: no save stands waiting for all of them.
            var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
            _texts = default;
            _texts = (texts.Count > 0, NoteTextStore.MoveOut(texts, Path.Combine(folder, NoteTextStore.TextFolderName), deadline)
                | NoteTextStore.MoveOut(versions, Path.Combine(folder, NoteTextStore.HistoryFolderName), deadline));
        });
    }

    private static List<NoteDocument> CopiesOf(IEnumerable<NoteCardViewModel> cards) => [.. cards.Select(card =>
    {
        var copy = EditorHosting.Clone(card.Document);
        // An app from before there could be several reminders reads the first.
        var first = copy.Schedules.FirstOrDefault();
        (copy.ScheduledAt, copy.ScheduleNote) = (first?.ScheduledAt, first?.Note ?? string.Empty);
        return copy;
    })];

    private protected override void Written(bool made)
    {
        if (!made) return;
        if (_texts.Moved) IndexTexts();
        if (_texts.More)
        {
            // Goes on a moment later, so that a save asked meanwhile comes in between.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) => { timer.Stop(); Save(); };
            timer.Start();
        }
        else if (_oldTextsMoving)
        {
            // The old library was read whole once; now that its texts have files, its memory goes
            // back to Windows rather than staying with the app for the rest of its run.
            _oldTextsMoving = false;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    // ---- Searching ----------------------------------------------------------------------------------------------

    private NoteSearchIndex? _search;
    /// <summary>For each word of <see cref="_foundFor"/>, the files of the texts holding it.</summary>
    private Dictionary<string, HashSet<string>>? _found;
    private string? _foundFor;
    private bool _finding;

    private protected override bool HoldsText(NoteCardViewModel item, string word)
        => _foundFor == SearchQuery && item.Document.Text.File is { } file && _found!.TryGetValue(word, out var files) && files.Contains(file);

    /// <summary>A new query waits for the words found inside the notes, so that the lists change once.</summary>
    private protected override void ApplyFilters(bool rebuildGroups = true)
    {
        if (!FindInTexts()) base.ApplyFilters(rebuildGroups);
    }

    /// <summary>Asks the index which texts hold the query's words, unless it has answered for this query;
    /// true while the answer is awaited. The filter runs again with the answer.</summary>
    private bool FindInTexts()
    {
        var query = SearchQuery;
        if (_search is null || _words.Length == 0 || query == _foundFor) return false;
        if (_finding) return true;
        _finding = true;
        _search.Find(_words).ContinueWith(found =>
        {
            _finding = false;
            if (query == SearchQuery)
            {
                if (!found.IsCompletedSuccessfully) CrashLog.Append("NoteSearchFind", found.Exception!);
                // Unanswered, titles, tags and dates still match.
                (_found, _foundFor) = (found.IsCompletedSuccessfully ? found.Result : [], query);
            }
            ApplyFilters();
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return true;
    }

    internal override async Task<IEnumerable<Guid>> Holding(string[] words)
    {
        if (_search is null) return [];
        try
        {
            var found = await _search.Find(words);
            return [.. _items.Select(card => card.Document).Where(note => note.Text.File is { } file && words.All(word => found[word].Contains(file))).Select(note => note.Id)];
        }
        // Unanswered, titles are still found.
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException) { CrashLog.Append("FindInContents", error); return []; }
    }

    /// <summary>Indexes the texts that have their files, then asks again for a search under way.</summary>
    private void IndexTexts()
    {
        var texts = AllDocuments().Where(note => note.Text.File is not null).DistinctBy(note => note.Text.File, StringComparer.OrdinalIgnoreCase)
            .Select(note => (note.Text.File!, note.Text.Folder, note.ContentFormat)).ToList();
        _search ??= new NoteSearchIndex(FolderOf(NoteSearchIndex.FileName));
        _search.Add(texts).ContinueWith(added =>
        {
            // A search typed before the index was ready is answered now too.
            if (!added.IsCompletedSuccessfully || _words.Length == 0 || !added.Result && _foundFor == SearchQuery) return;
            var shown = _items.Select(Shows).ToList();
            var query = SearchQuery;
            _foundFor = null;
            _search.Find(_words).ContinueWith(found =>
            {
                if (!found.IsCompletedSuccessfully || _finding || _foundFor is not null || query != SearchQuery) return;
                (_found, _foundFor) = (found.Result, query);
                if (!_items.Select(Shows).SequenceEqual(shown)) ApplyFilters();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
