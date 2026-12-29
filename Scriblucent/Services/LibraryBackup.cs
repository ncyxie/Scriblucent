using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>What a backup says about itself.</summary>
internal sealed record BackupInfo(int Format, DateTime Made, int Notes, int FlashcardSets, int Quizzes, int MindMaps);

/// <summary>What of a backup cannot be brought back as it was, by what the person calls it (names in the resources).</summary>
/// <param name="Lost">What cannot be read at all.</param>
/// <param name="Damaged">How many files of each came out changed or cut short.</param>
internal sealed record BackupDamage(IReadOnlyList<string> Lost, IReadOnlyDictionary<string, int> Damaged) { internal bool IsAny => Lost.Count + Damaged.Count > 0; }

/// <summary>A file chosen to restore from is no backup, is damaged, or was made by a newer app.</summary>
internal sealed class NotABackupException(bool newer = false, Exception? cause = null) : Exception(null, cause) { internal bool Newer { get; } = newer; }

/// <summary>
/// Everything people made, in one file, and back. Restoring takes two steps, for nothing of the library may
/// be open while it is replaced: the backup is unpacked and checked beside the library, and put in its place
/// when the app starts next, before anything is read (<see cref="Finish"/>).
/// </summary>
internal static class LibraryBackup
{
    internal const int Format = 1;
    private const string InfoName = "scriblucent-backup.json", SettingsName = "settings.json", StagedName = "Restoring", ReplacedName = "Replaced", PlanName = "ready.json";
    /// <summary>The backups the app makes by itself before a restore.</summary>
    internal const string OwnFolder = "Backups";

    /// <summary>What a library is made of. Models, logs and the browser's own files are not it, and the search
    /// index is made anew from the notes.</summary>
    internal static readonly string[] Files =
        ["notes.json", "flashcard-sets.json", "flashcard-sets-history.json", "quizzes.json", "quizzes-history.json", "mind-maps.json", "mind-maps-history.json", StudyLog.FileName, SettingsName];
    internal static readonly string[] Folders =
        ["NotesText", "NotesMedia", "NotesHistory", "FlashcardMedia", "flashcard-sets-history", "quizzes-history", "mind-maps-history", "Dictionaries"];
    private static readonly string[] MadeAnew = ["NotesSearch.db", "NotesSearch.db-wal", "NotesSearch.db-shm"];
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".mp3", ".mp4", ".zip", ".pdf" };

    private sealed record Plan(string[] Names, string Before);

    /// <summary>Writes the library in <paramref name="folder"/> into one file; nothing is left of one that could not be finished.</summary>
    internal static void Create(string folder, string path, AppSettings settings, BackupInfo info)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var unfinished = path + ".tmp";
        try
        {
            AtomicFileWriter.Write(path, stream =>
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                WriteJson(archive, InfoName, info);
                // The settings as they are now; what the bell remembers belongs to the moment, not to the library.
                var kept = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
                kept.Bell = new();
                kept.LastBackupAt = info.Made;
                WriteJson(archive, SettingsName, kept);
                // The lists before the texts and pictures they name: those are only ever added while this runs.
                foreach (var name in Files) if (name != SettingsName) Add(archive, Path.Combine(folder, name), name);
                foreach (var name in Folders)
                {
                    var root = Path.Combine(folder, name);
                    if (!Directory.Exists(root)) continue;
                    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                        if (!file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) Add(archive, file, Path.GetRelativePath(folder, file).Replace('\\', '/'));
                }
            });
        }
        catch
        {
            try { File.Delete(unfinished); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void WriteJson<T>(ZipArchive archive, string name, T value)
    {
        using var stream = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
        JsonSerializer.Serialize(stream, value);
    }

    private static void Add(ZipArchive archive, string file, string name)
    {
        // Gone since it was listed: nothing in the library names it any more.
        using var source = Library.LibraryFiles.Open(file);
        if (source is null) return;
        var entry = archive.CreateEntry(name, Pictures.Contains(Path.GetExtension(file)) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
        using var target = entry.Open();
        source.CopyTo(target);
    }

    /// <summary>What a backup says about itself, once it is known to be one.</summary>
    internal static BackupInfo Read(string path) => Checked(() =>
    {
        using var archive = ZipFile.OpenRead(path);
        return ReadInfo(archive);
    });

    private static BackupInfo ReadInfo(ZipArchive archive)
    {
        using var stream = (archive.GetEntry(InfoName) ?? throw new NotABackupException()).Open();
        var info = JsonSerializer.Deserialize<BackupInfo>(stream) ?? throw new NotABackupException();
        return info.Format is >= 1 and <= Format ? info : throw new NotABackupException(newer: info.Format > Format);
    }

    private static T Checked<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is InvalidDataException or JsonException or NotSupportedException) { throw new NotABackupException(cause: error); }
    }

    /// <summary>Unpacks a backup beside the library and checks every file of it. The library itself is not touched.</summary>
    /// <returns>What is damaged: a file with a few letters or dots wrong is still worth more than none.</returns>
    internal static BackupDamage Unpack(string folder, string path) => Checked(() =>
    {
        var damaged = new List<string>();
        Discard(folder);
        var staged = Path.Combine(folder, StagedName);
        using var archive = ZipFile.OpenRead(path);
        ReadInfo(archive);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName == InfoName || entry.FullName.EndsWith('/')) continue;
            var parts = entry.FullName.Split('/');
            // Only what a library is made of, and only into its own places.
            if (parts.Any(part => part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                || !(parts.Length == 1 ? Files : Folders).Contains(parts[0], StringComparer.OrdinalIgnoreCase)) throw new NotABackupException();
            var target = Path.Combine([staged, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!Extract(entry, target)) damaged.Add(parts[0]);
        }
        var lost = new List<string>();
        foreach (var name in Files.Where(name => name.EndsWith(".json", StringComparison.Ordinal) && File.Exists(Path.Combine(staged, name))))
            try
            {
                using var stream = File.OpenRead(Path.Combine(staged, name));
                using var _ = JsonDocument.Parse(stream);
            }
            catch (JsonException)
            {
                File.Delete(Path.Combine(staged, name));
                damaged.RemoveAll(other => other == name);
                lost.Add(name);
            }
        if (lost.Count > 0 && !Lists.Any(name => File.Exists(Path.Combine(staged, name)))) throw new NotABackupException();
        return new BackupDamage([.. lost.Select(Called).Distinct()], damaged.GroupBy(Called).ToDictionary(files => files.Key, files => files.Count()));
    });

    private static readonly string[] Lists = ["notes.json", "flashcard-sets.json", "quizzes.json", "mind-maps.json"];
    private static string Called(string name) => name switch
    {
        "notes.json" or "NotesText" => "NotesDashboard",
        "flashcard-sets.json" => "FlashcardsDashboard",
        "quizzes.json" => "QuizzesDashboard",
        "mind-maps.json" => "MindMapsDashboard",
        "NotesMedia" or "FlashcardMedia" => "BackupPictures",
        _ => "BackupOther"
    };

    [DllImport("ntdll.dll")] private static extern uint RtlComputeCrc32(uint before, byte[] bytes, int count);

    /// <summary>False when what comes out is not what was put in: .NET does not compare it with the sum a zip keeps of each file.</summary>
    private static bool Extract(ZipArchiveEntry entry, string path)
    {
        using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using var source = entry.Open();
            var (sum, bytes) = (0u, new byte[81920]);
            for (int read; (read = source.Read(bytes)) > 0;)
            {
                sum = RtlComputeCrc32(sum, bytes, read);
                target.Write(bytes, 0, read);
            }
            return sum == entry.Crc32 && target.Length == entry.Length;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or EndOfStreamException) { return false; }
    }

    /// <summary>What is unpacked takes the library's place at the next start.</summary>
    /// <param name="before">The backup that holds the library as it was.</param>
    internal static void Approve(string folder, string before)
    {
        var staged = Path.Combine(folder, StagedName);
        var names = Directory.EnumerateFileSystemEntries(staged).Select(entry => Path.GetFileName(entry)!).ToArray();
        AtomicFileWriter.WriteAllText(Path.Combine(staged, PlanName), JsonSerializer.Serialize(new Plan(names, before)));
    }

    internal static void Discard(string folder)
    {
        var staged = Path.Combine(folder, StagedName);
        if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
    }

    /// <summary>Puts an approved backup in the library's place. Stopped anywhere, it goes on from there when
    /// called again. Nothing of the library may be open.</summary>
    /// <returns>The backup of the library as it was; null when there was nothing to put in place.</returns>
    internal static string? Finish(string folder)
    {
        var staged = Path.Combine(folder, StagedName);
        if (!Directory.Exists(staged)) return null;
        var plan = Path.Combine(staged, PlanName);
        if (!File.Exists(plan)) { Discard(folder); return null; }
        var (names, before) = JsonSerializer.Deserialize<Plan>(File.ReadAllText(plan))!;
        var replaced = Path.Combine(staged, ReplacedName);
        Directory.CreateDirectory(replaced);
        foreach (var name in Files.Concat(Folders).Concat(MadeAnew))
        {
            string target = Path.Combine(folder, name), source = Path.Combine(staged, name);
            var comes = names.Contains(name, StringComparer.OrdinalIgnoreCase);
            // Already in its place from a start that was cut short.
            if (comes && !Path.Exists(source)) continue;
            if (Path.Exists(target)) Patiently(() => Directory.Move(target, Path.Combine(replaced, name)));
            if (comes) Patiently(() => Directory.Move(source, target));
        }
        File.Delete(plan);
        try { Discard(folder); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("Backup", error); }
        return before;
    }

    /// <summary>A virus scanner or a sync may hold a file for a moment.</summary>
    internal static void Patiently(Action move)
    {
        for (var attempt = 1; ; attempt++)
            try { move(); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < 20) { Thread.Sleep(100); }
    }
}
