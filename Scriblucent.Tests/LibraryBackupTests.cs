using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Tests;

public sealed class LibraryBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "backup-" + Guid.NewGuid().ToString("N"));
    private string Folder => Path.Combine(_root, "library");
    private string Backup => Path.Combine(_root, "saved", "Backup.zip");
    private static readonly BackupInfo Info = new(LibraryBackup.Format, new(2026, 12, 25, 14, 0, 0), 2, 1, 0, 3);
    public LibraryBackupTests() => Directory.CreateDirectory(Folder);
    public void Dispose() => Directory.Delete(_root, true);

    private void Put(string name, string text) { var path = Path.Combine(Folder, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    private Dictionary<string, string> Library() => Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(Folder, file).Replace('\\', '/'), File.ReadAllText);

    [Fact]
    public void A_library_comes_back_as_it_was()
    {
        foreach (var name in LibraryBackup.Files) Put(name, name.EndsWith(".json") ? "{\"a\":1}" : "line\n");
        foreach (var name in LibraryBackup.Folders) { Put(name + "/one.png", name); Put(name + "/deeper/two.txt", name); }
        Put("NotesSearch.db", "old index"); Put("Models/large.bin", "model"); Put("WebView2/cache", "x"); Put("Logs/crash.log", "x");
        var before = Library();
        LibraryBackup.Create(Folder, Backup, new AppSettings { Theme = "Dark", Bell = new() { DoNotDisturb = true } }, Info);
        Assert.Equal(Info, LibraryBackup.Read(Backup));
        using (var zip = ZipFile.OpenRead(Backup)) Assert.DoesNotContain(zip.Entries, entry => entry.FullName.Contains("Models") || entry.FullName.Contains("WebView2") || entry.FullName.Contains("Logs") || entry.FullName.Contains("NotesSearch"));

        // Another library altogether, with documents the backup does not know.
        Put("notes.json", "{\"b\":2}"); Put("NotesText/new.txt", "new"); File.Delete(Path.Combine(Folder, "quizzes.json"));
        var changed = Library();
        LibraryBackup.Unpack(Folder, Backup);
        // Not approved: a start leaves everything as it is.
        Assert.Null(LibraryBackup.Finish(Folder));
        Assert.Equal(changed, Library());

        LibraryBackup.Unpack(Folder, Backup);
        LibraryBackup.Approve(Folder, "before.zip");
        Assert.Equal("before.zip", LibraryBackup.Finish(Folder));
        var after = Library();
        before.Remove("NotesSearch.db"); before.Remove("settings.json", out _);
        var settings = JsonSerializer.Deserialize<AppSettings>(after["settings.json"])!; after.Remove("settings.json");
        Assert.Equal(before.OrderBy(file => file.Key), after.OrderBy(file => file.Key));
        Assert.Equal(("Dark", false, Info.Made), (settings.Theme, settings.Bell.DoNotDisturb, settings.LastBackupAt));
        Assert.Null(LibraryBackup.Finish(Folder));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void A_restore_cut_short_goes_on_at_the_next_start(int held)
    {
        Put("notes.json", "{\"old\":1}"); Put("NotesText/a.txt", "old"); Put("study-log.txt", "old"); Put("quizzes.json", "[]");
        LibraryBackup.Create(Folder, Backup, new AppSettings(), Info);
        Put("notes.json", "{\"new\":1}"); Put("NotesText/a.txt", "new"); Put("study-log.txt", "new"); Put("mind-maps.json", "[]");
        LibraryBackup.Unpack(Folder, Backup); LibraryBackup.Approve(Folder, "before.zip");
        // A file in the way stops it part of the way.
        using (new FileStream(Path.Combine(Folder, new[] { "notes.json", "study-log.txt", "mind-maps.json", "NotesText/a.txt" }[held]), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<Exception>(() => LibraryBackup.Finish(Folder));
        Assert.Equal("before.zip", LibraryBackup.Finish(Folder));
        var after = Library();
        Assert.Equal(("{\"old\":1}", "old", "old", "[]", false), (after["notes.json"], after["NotesText/a.txt"], after["study-log.txt"], after["quizzes.json"], after.ContainsKey("mind-maps.json")));
        Assert.False(Directory.Exists(Path.Combine(Folder, "Restoring")));
    }

    private void Zip(params (string Name, string Text)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
        using var zip = ZipFile.Open(Backup, ZipArchiveMode.Create);
        foreach (var (name, text) in entries) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
    }

    [Theory]
    [InlineData("../outside.json")] [InlineData("NotesText/../../outside.txt")] [InlineData("WebView2/x")] [InlineData("other.json")] [InlineData("C:/x.txt")] [InlineData("NotesText/a:b")] [InlineData("NotesText")]
    public void A_file_with_anything_else_in_it_is_refused(string name)
    {
        Put("notes.json", "{}"); var before = Library();
        Zip(("scriblucent-backup.json", JsonSerializer.Serialize(Info)), ("notes.json", "{}"), (name, "x"));
        Assert.Throws<NotABackupException>(() => LibraryBackup.Unpack(Folder, Backup));
        LibraryBackup.Discard(Folder);
        Assert.Equal(before, Library());
        Assert.False(File.Exists(Path.Combine(_root, "outside.json")) || File.Exists(Path.Combine(_root, "outside.txt")));
    }

    [Fact]
    public void Damaged_foreign_and_newer_files_are_told_apart()
    {
        Zip(("page.json", "{}")); Assert.False(Assert.Throws<NotABackupException>(() => LibraryBackup.Read(Backup)).Newer);
        File.Delete(Backup); Zip(("scriblucent-backup.json", JsonSerializer.Serialize(Info with { Format = 2 })));
        Assert.True(Assert.Throws<NotABackupException>(() => LibraryBackup.Read(Backup)).Newer);
        File.WriteAllText(Backup, "not a zip"); Assert.Throws<NotABackupException>(() => LibraryBackup.Read(Backup));
        File.Delete(Backup); Zip(("scriblucent-backup.json", JsonSerializer.Serialize(Info)), ("notes.json", "{\"cut"));
        Assert.Throws<NotABackupException>(() => LibraryBackup.Unpack(Folder, Backup));
    }

    [Fact]
    public void One_wrong_byte_never_changes_what_is_in_a_file_unsaid()
    {
        Put("notes.json", "{\"notes\":[1,2,3]}"); Put("quizzes.json", "[]"); Put("NotesText/a.gz", "text of a note, text of a note"); Put("NotesMedia/a.png", "a picture"); Put("Dictionaries/lt.dic", "words");
        LibraryBackup.Create(Folder, Backup, new AppSettings(), Info);
        var whole = File.ReadAllBytes(Backup); var staged = Path.Combine(Folder, "Restoring");
        Dictionary<string, string> Unpacked() => Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(staged, file), file => Convert.ToHexString(File.ReadAllBytes(file)));
        Assert.False(LibraryBackup.Unpack(Folder, Backup).IsAny); var right = Unpacked();
        var told = 0;
        for (var at = 0; at < whole.Length; at += 7)
        {
            var bytes = (byte[])whole.Clone(); bytes[at] ^= 0x15; File.WriteAllBytes(Backup, bytes);
            try
            {
                if (LibraryBackup.Unpack(Folder, Backup).IsAny) told++;
                else Assert.Equal(right.Values.Order(), Unpacked().Values.Order()); // a file's own name is the one thing nothing guards
            }
            catch (NotABackupException) { }
        }
        Assert.True(told > 100, $"{told} told");
    }

    [Fact]
    public void What_is_damaged_is_named_and_the_rest_comes_back()
    {
        Zip(("scriblucent-backup.json", JsonSerializer.Serialize(Info)), ("notes.json", "{}"), ("quizzes.json", "[{\"cut"), ("NotesMedia/a.png", "MARKED picture"), ("NotesText/b.gz", "whole"));
        var bytes = File.ReadAllBytes(Backup);
        using (var zip = ZipFile.Open(Backup, ZipArchiveMode.Update)) { zip.GetEntry("NotesMedia/a.png")!.Delete(); using var plain = zip.CreateEntry("NotesMedia/a.png", CompressionLevel.NoCompression).Open(); plain.Write("MARKED picture"u8); }
        bytes = File.ReadAllBytes(Backup); bytes[bytes.AsSpan().IndexOf("MARKED"u8)] = (byte)'m'; File.WriteAllBytes(Backup, bytes);
        var damage = LibraryBackup.Unpack(Folder, Backup);
        Assert.Equal(["QuizzesDashboard"], damage.Lost);
        Assert.Equal(new Dictionary<string, int> { ["BackupPictures"] = 1 }, damage.Damaged);
        LibraryBackup.Approve(Folder, "before.zip"); LibraryBackup.Finish(Folder);
        var after = Library();
        Assert.Equal(("mARKED picture", "whole", "{}", false), (after["NotesMedia/a.png"], after["NotesText/b.gz"], after["notes.json"], after.ContainsKey("quizzes.json")));
    }

    [Fact]
    public void One_that_could_not_be_finished_leaves_the_last_one_alone()
    {
        Put("notes.json", "{}"); LibraryBackup.Create(Folder, Backup, new AppSettings(), Info);
        var whole = File.ReadAllBytes(Backup);
        using (new FileStream(Path.Combine(Folder, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => LibraryBackup.Create(Folder, Backup, new AppSettings(), Info));
        Assert.Equal(whole, File.ReadAllBytes(Backup));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(Backup)!));
    }

    [Fact]
    public void Every_library_is_in_it()
    {
        foreach (var (file, history) in new[] { (new FlashcardKind().FileName, new FlashcardKind().HistoryName), (new QuizKind().FileName, new QuizKind().HistoryName), (new MindMapKind().FileName, new MindMapKind().HistoryName) })
        { Assert.Contains(file, LibraryBackup.Files); Assert.Contains(history + ".json", LibraryBackup.Files); Assert.Contains(history, LibraryBackup.Folders); }
    }
}
