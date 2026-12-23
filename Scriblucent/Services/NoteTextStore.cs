using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>
/// The text of a note or of one of its earlier versions. It starts inside the note and moves to a file of
/// its own when the library is saved. Every copy of the note shares this one object, so what has moved
/// once has moved for the open editors too, and its memory is free.
/// </summary>
public sealed class NoteText
{
    private string? _inside;
    // A note's text last read from its file, while anything still holds it: opening a note looks at its text several times.
    private WeakReference<string>? _read;

    internal NoteText(string? text, string? file = null) { _inside = text; File = file; }

    /// <summary>The text while it is still inside the note; null once it has its file.</summary>
    internal string? Inside => Volatile.Read(ref _inside);
    internal string? File { get; private set; }
    internal string? Folder { get; set; }
    /// <summary>The length once known, saved with the note so that nothing has to be looked up.</summary>
    internal int? KnownLength { get; set; }

    /// <summary>How long the text is, told without reading it: its characters, or its file's bytes
    /// (the same for the web editor's notes, which are stored in plain ASCII). 0 when it has no readable file.</summary>
    internal int Length => Inside?.Length ?? (KnownLength ??= NoteTextStore.Length(Folder, File)) ?? 0;

    /// <summary>The text, from its file when it has one; null when that cannot be read. A note's own text
    /// is <paramref name="kept"/> while in use; an earlier version is read anew each time.</summary>
    internal string? Read(bool kept = false)
    {
        if (Inside is { } inside) return inside;
        if (!kept) return NoteTextStore.Read(Folder, File);
        // Whoever asks while it is being read waits for that, rather than reading it too.
        lock (this)
        {
            if (_read is not null && _read.TryGetTarget(out var known)) return known;
            var text = NoteTextStore.Read(Folder, File);
            if (text is not null) _read = new(text);
            return text;
        }
    }

    /// <summary>What the text's file is or will be called. It is made from the text, so equal names
    /// mean equal texts, and a text never has to be read to be told apart.</summary>
    internal string Name => File ?? NoteTextStore.Name(Inside ?? string.Empty);

    /// <summary>Moves the text to its file. It is let go only when the file is known to hold it.</summary>
    internal void MoveOut(string folder)
    {
        lock (this)
        {
            if (Inside is not { Length: > 0 } text) return;
            File = NoteTextStore.Put(folder, text);
            Folder = folder;
            KnownLength = text.Length;
            Volatile.Write(ref _inside, null);
        }
    }
}

/// <summary>
/// The notes' texts and their earlier versions' texts, beside the library: compressed files written once,
/// named by what they hold. Inside notes.json, every text stayed in memory, and each save of any note
/// wrote all of them again.
/// </summary>
internal static class NoteTextStore
{
    internal const string TextFolderName = "NotesText";
    internal const string HistoryFolderName = "NotesHistory";
    // A file found unused must not be deleted while a save finds it useful again.
    private static readonly Lock Files = new();
    /// <summary>Files read back since the app started, by their size and time then: a copy naming one again
    /// does not read it again, unless the file has changed since.</summary>
    private static readonly Dictionary<string, (long, DateTime)> Checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Moves out the texts still inside their notes, at least one and until <paramref name="deadline"/>
    /// (a <see cref="Stopwatch"/> time); true when the time ended first. One that cannot be written stays
    /// inside, so the save it belongs to goes on as it would without this.</summary>
    internal static bool MoveOut(IReadOnlyList<NoteText> texts, string folder, long deadline)
    {
        for (var i = 0; i < texts.Count; i++)
            try
            {
                if (i > 0 && Stopwatch.GetTimestamp() > deadline) return true;
                texts[i].MoveOut(folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                CrashLog.Append("NoteTextWrite", error);
                return false;
            }
        return false;
    }

    /// <summary>The texts of these notes still inside them, the longest first: they shrink the library most.</summary>
    internal static List<NoteText> Inside(IEnumerable<NoteDocument> notes)
        => [.. notes.Select(note => note.Text).Where(text => text.Inside is { Length: > 0 }).OrderByDescending(text => text.Inside?.Length ?? 0)];

    /// <summary>The earlier versions of these notes whose text is still inside them.</summary>
    internal static List<NoteText> HistoryInside(IEnumerable<NoteDocument> notes)
        => [.. notes.SelectMany(note => note.EditHistory ?? []).Select(version => version.Text).Where(text => text.Inside is { Length: > 0 })];

    internal static string Name(string text) => FileName(Encoding.UTF8.GetBytes(text));

    private static string FileName(ReadOnlySpan<byte> text) => Convert.ToHexString(SHA256.HashData(text))[..40].ToLowerInvariant() + ".gz";

    internal static string Put(string folder, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var file = FileName(bytes);
        var path = Path.Combine(folder, file);
        lock (Files)
        {
            var known = new FileInfo(path);
            if (known.Exists && (Checked.GetValueOrDefault(path) == (known.Length, known.LastWriteTimeUtc) || Read(folder, file) == text))
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                Checked[path] = Stamp(path);
                return file;
            }
            Directory.CreateDirectory(folder);
            var temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var packed = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true)) packed.Write(bytes);
                // On the disk itself: the text leaves notes.json right after.
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            if (Read(folder, file) != text) throw new IOException("A note's text did not read back as written.");
            Checked[path] = Stamp(path);
            return file;
        }
    }

    private static (long, DateTime) Stamp(string path) { var info = new FileInfo(path); return (info.Length, info.LastWriteTimeUtc); }

    internal static string? Read(string? folder, string? file)
    {
        if (NoteMediaStore.Resolve(folder, file) is not { } path) return null;
        try
        {
            using var packed = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var content = new MemoryStream();
            packed.CopyTo(content);
            var bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
            // The name tells what the file held: one cut short must not pass for a shorter text.
            return FileName(bytes) == file ? Encoding.UTF8.GetString(bytes) : throw new InvalidDataException("A note's text is damaged: " + file);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            CrashLog.Append("NoteTextRead", error);
            return null;
        }
    }

    /// <summary>The length of the text in a file, in bytes: a compressed file ends with it.</summary>
    internal static int? Length(string? folder, string? file)
    {
        if (NoteMediaStore.Resolve(folder, file) is not { } path) return null;
        try
        {
            using var packed = File.OpenRead(path);
            Span<byte> length = stackalloc byte[4];
            if (packed.Length < length.Length) return null;
            packed.Seek(-length.Length, SeekOrigin.End);
            packed.ReadExactly(length);
            return (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(length), int.MaxValue);
        }
        // Reading the text tells what is wrong with it.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Deletes the files no text names: versions over the limit, texts edited away, notes gone from the trash.</summary>
    internal static void Sweep(string folder, IReadOnlySet<string> used)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var path in Directory.EnumerateFiles(folder))
            lock (Files)
                try
                {
                    if (!used.Contains(Path.GetFileName(path)) && File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1)) File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
