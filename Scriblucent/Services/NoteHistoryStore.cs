using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>
/// The text of one earlier version of a note. It starts inside the note and moves to a file of its
/// own when the library is saved. Every copy of the note shares this one object, so what has moved
/// once has moved for the open editors too, and its memory is free.
/// </summary>
public sealed class NoteVersionText
{
    private string? _inside;

    internal NoteVersionText(string? text, string? file = null) { _inside = text; File = file; }

    /// <summary>The text while it is still inside the note; null once it has its file.</summary>
    internal string? Inside => Volatile.Read(ref _inside);
    internal string? File { get; private set; }
    internal string? Folder { get; set; }

    /// <summary>The text, from its file when it has one; null when that cannot be read.</summary>
    internal string? Read() => Inside ?? NoteHistoryStore.Read(Folder, File);

    /// <summary>Moves the text to its file. It is let go only when the file is known to hold it.</summary>
    internal void MoveOut(string folder)
    {
        lock (this)
        {
            if (Inside is not { Length: > 0 } text) return;
            File = NoteHistoryStore.Put(folder, text);
            Folder = folder;
            Volatile.Write(ref _inside, null);
        }
    }
}

/// <summary>
/// The earlier versions' texts, beside the library: compressed files written once, named by what they
/// hold. Inside notes.json, each save of any note would write all of them again.
/// </summary>
internal static class NoteHistoryStore
{
    internal const string FolderName = "NotesHistory";
    // A file found unused must not be deleted while a save finds it useful again.
    private static readonly Lock Files = new();

    /// <summary>Moves out the versions still inside their notes, at least one and for about
    /// <paramref name="limit"/>; true when the time ended first. One that cannot be written stays
    /// inside, so the save it belongs to goes on as it would without this.</summary>
    internal static bool MoveOut(IReadOnlyList<NoteVersionText> versions, string folder, TimeSpan limit)
    {
        var began = Stopwatch.GetTimestamp();
        for (var i = 0; i < versions.Count; i++)
            try
            {
                if (i > 0 && Stopwatch.GetElapsedTime(began) > limit) return true;
                versions[i].MoveOut(folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                CrashLog.Append("NoteHistoryWrite", error);
                return false;
            }
        return false;
    }

    /// <summary>The versions of these notes whose text is still inside them.</summary>
    internal static List<NoteVersionText> Inside(IEnumerable<NoteDocument> notes)
        => [.. notes.SelectMany(note => note.EditHistory ?? []).Select(version => version.Text).Where(text => text.Inside is { Length: > 0 })];

    private static string FileName(ReadOnlySpan<byte> text) => Convert.ToHexString(SHA256.HashData(text))[..40].ToLowerInvariant() + ".gz";

    internal static string Put(string folder, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var file = FileName(bytes);
        var path = Path.Combine(folder, file);
        lock (Files)
        {
            if (File.Exists(path) && Read(folder, file) == text)
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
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
            return Read(folder, file) == text ? file : throw new IOException("An earlier version of a note did not read back as written.");
        }
    }

    internal static string? Read(string? folder, string? file)
    {
        if (NoteMediaStore.Resolve(folder, file) is not { } path) return null;
        try
        {
            using var packed = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var content = new MemoryStream();
            packed.CopyTo(content);
            var bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
            // The name tells what the file held: one cut short must not pass for a shorter version.
            return FileName(bytes) == file ? Encoding.UTF8.GetString(bytes) : throw new InvalidDataException("An earlier version of a note is damaged: " + file);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            CrashLog.Append("NoteHistoryRead", error);
            return null;
        }
    }

    /// <summary>Deletes the files no version names: versions over the limit, notes gone from the trash.</summary>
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
