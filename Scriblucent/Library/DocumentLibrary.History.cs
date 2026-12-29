using System.IO;
using System.Text.Json;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>
/// The earlier versions of its documents, in files of their own beside the library's: the library's
/// file does not grow with them, and what is exported or copied never carries them along.
/// </summary>
public partial class DocumentLibrary<TDocument, TItem>
{
    private Dictionary<Guid, List<DocumentVersion>> _versions = [];
    /// <summary>Counts the changes to them, and up to which one the file holds them.</summary>
    private int _versionsNow, _versionsWritten;

    private static string HistoryPath(string name, string folder) => Path.Combine(folder, name + ".json");

    IReadOnlyList<DocumentVersion> IDocumentLibrary.Versions(Guid id) => _versions.GetValueOrDefault(id) ?? [];

    string? IDocumentLibrary.Describe(DocumentVersion version) => Read(version) is { } document ? _kind.Describe(document) : null;

    private static TDocument? Read(DocumentVersion version)
    {
        try { return version.Content is { } text ? JsonSerializer.Deserialize<TDocument>(text) : null; }
        catch (JsonException error) { CrashLog.Append("VersionRead", error); return null; }
    }

    /// <summary>Keeps the state a change from the editor replaces, if it is one to keep. Taking something
    /// out always is one: nothing else would bring it back.</summary>
    private void KeepVersion(TDocument before, TDocument after, DateTime? openedAt)
    {
        var history = _versions.GetValueOrDefault(before.Id) ?? [];
        if (!DocumentHistory.Keeps(history, openedAt) && _kind.Parts(before).All(_kind.Parts(after).ToHashSet().Contains)) return;
        // Studying changes a set or a quiz all the time, and is nothing to go back from.
        if (_kind.Authored(before) == _kind.Authored(after)) return;
        DocumentHistory.Add(history, new DocumentVersion
        {
            Content = _kind.Version(before), Title = before.Title, Tags = [.. before.Tags],
            Files = _kind.FilesNamedBy([before]) is { Count: > 0 } files ? [.. files] : null
        }, openedAt);
        _versions[before.Id] = history;
        _versionsNow++;
    }

    /// <summary>A document as an earlier version has it, saved; what is learnt since stays, and the
    /// state it replaces becomes a version.</summary>
    void IDocumentLibrary.BringBack(Guid id, DocumentVersion version, Action<bool> done)
    {
        if (Find(id) is not { } known || Read(version) is not { } old) { done(false); return; }
        var document = EditorHosting.Clone(known.Document);
        _kind.BringBack(document, old);
        CommitFromEditor(document, done);
    }

    /// <summary>What writes the versions before the library that no longer holds them; null when their
    /// file has them all.</summary>
    private Action? CaptureVersions()
    {
        var now = _versionsNow;
        if (Volatile.Read(ref _versionsWritten) == now || _kind.HistoryName is not { } name) return null;
        var versions = _versions.ToDictionary(pair => pair.Key, pair => pair.Value.ConvertAll(version => version.Clone()));
        var (folder, path) = (Path.Combine(_host.LibraryFolder, name), HistoryPath(name, _host.LibraryFolder));
        return () =>
        {
            if (Volatile.Read(ref _versionsWritten) == now) return;
            NoteTextStore.MoveOut([.. versions.Values.SelectMany(list => list).Select(version => version.Text).Where(text => text.Inside is { Length: > 0 })], folder, long.MaxValue);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFileWriter.Write(path, stream => JsonSerializer.Serialize(stream, versions, StoreOptions));
            Volatile.Write(ref _versionsWritten, now);
        };
    }

    private static Dictionary<Guid, List<DocumentVersion>> ReadVersions(LibraryKind<TDocument, TItem> kind, string folder, HashSet<Guid> known)
    {
        if (kind.HistoryName is not { } name) return [];
        var path = HistoryPath(name, folder);
        try
        {
            using var stream = LibraryFiles.Open(path);
            if (stream is null) return [];
            var versions = JsonSerializer.Deserialize<Dictionary<Guid, List<DocumentVersion>>>(stream) ?? [];
            foreach (var id in versions.Keys.Where(id => !known.Contains(id)).ToList()) versions.Remove(id);
            foreach (var version in versions.Values.SelectMany(list => list)) version.Text.Folder = Path.Combine(folder, name);
            return versions;
        }
        // The documents themselves are whole: they open without their versions, whose file is kept aside.
        // One that cannot be reached is another matter: the load fails, or the next save would replace it.
        catch (JsonException error)
        {
            CrashLog.Append("VersionsLoad", error);
            LibraryFiles.KeepAside(path);
            return [];
        }
    }

    /// <summary>Forgets the versions of documents gone for good.</summary>
    private void ForgetVersions()
    {
        var known = _items.Concat(_trash).Select(item => item.Document.Id).ToHashSet();
        var gone = _versions.Keys.Where(id => !known.Contains(id)).ToList();
        foreach (var id in gone) _versions.Remove(id);
        if (gone.Count > 0) _versionsNow++;
    }

    /// <summary>The files that documents and their versions name, or null when the kind has none.</summary>
    private static IReadOnlyList<string>? FilesNamed(LibraryKind<TDocument, TItem> kind, IEnumerable<TItem> items, Dictionary<Guid, List<DocumentVersion>> versions)
        => kind.FilesNamedBy(items.Select(item => item.Document)) is { } files
            ? [.. files.Concat(versions.Values.SelectMany(list => list).SelectMany(version => version.Files ?? [])).Distinct(StringComparer.OrdinalIgnoreCase)] : null;

    private void SweepVersionTexts()
    {
        if (_kind.HistoryName is not { } name) return;
        var used = _versions.Values.SelectMany(list => list).Select(version => version.Text.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = Path.Combine(_host.LibraryFolder, name);
        Task.Run(() => NoteTextStore.Sweep(folder, used));
    }
}
