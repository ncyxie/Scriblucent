using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

public sealed class NoteHistoryStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Scriblucent-history-tests", Guid.NewGuid().ToString("N"))).FullName;
    private string Library => Path.Combine(_directory, "notes.json");
    private string Backup => Path.Combine(_directory, "notes.before-history.json");
    private string History => Path.Combine(_directory, NoteHistoryStore.FolderName);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private const string Old = "b2xkIHJ0Zg==";
    private static string Modern(string text) => ScribDoc.Serialize(ScribDoc.Doc([new JsonObject
        { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) }]));

    /// <summary>A note saved again and again from an old one, as the editor does it.</summary>
    private static NoteDocument Edited(string name, int times)
    {
        var note = new NoteDocument { Title = name, Content = Old };
        for (var i = 0; i < times; i++) NoteContentSave.Apply(note, Modern($"{name} \"{i}\" ąčęėįšųūž 😀 </b>&"), ScribDoc.Format);
        return note;
    }

    private MainViewModel Model(params NoteDocument[] notes)
    {
        var model = new MainViewModel(new AppSettings { EnableAutoSave = false }, false, false) { PersistenceDirectoryOverride = _directory };
        foreach (var note in notes) model.Notes.Add(new NoteCardViewModel(note, _ => { }));
        return model;
    }

    /// <summary>Saves until every version has moved: one save moves what it has time for.</summary>
    private static void Save(MainViewModel model)
    {
        Assert.True(model.TrySaveNotes());
        for (var i = 0; i < 100 && NoteHistoryStore.Inside(model.Notes.Select(n => n.Document)).Count > 0; i++)
        {
            model.Notes[0].Document.LastModified = model.Notes[0].Document.LastModified.AddSeconds(1);
            Assert.True(model.TrySaveNotes());
        }
        Assert.Empty(NoteHistoryStore.Inside(model.Notes.Select(n => n.Document)));
    }

    /// <summary>The library as the app before this one wrote it.</summary>
    private void WriteOld(params NoteDocument[] notes) => File.WriteAllText(Library, JsonSerializer.Serialize(new NotesStoreData { Notes = [.. notes] }));

    private (List<NoteDocument> Notes, bool Old, bool MayMove) Load()
    {
        object result;
        try { result = typeof(MainViewModel).GetMethod("ReadNotesFromDisk", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [Library])!; }
        catch (TargetInvocationException error) { throw error.InnerException!; }
        T Get<T>(string name) => (T)result.GetType().GetProperty(name)!.GetValue(result)!;
        return (Get<List<NoteDocument>>("Docs"), Get<bool>("HasOldHistory"), Get<bool>("HistoryMayMove"));
    }

    private static List<(string?, string?)> Texts(NoteDocument note) => note.EditHistory.Select(v => (v.Content, v.Format)).ToList();

    [Fact]
    public void A_save_moves_the_versions_out_and_they_read_back_letter_for_letter()
    {
        var note = Edited("Note", 4); var before = Texts(note); var content = note.Content;
        Save(Model(note));
        Assert.All(note.EditHistory, version => Assert.Null(version.Text.Inside));
        Assert.Equal(before, Texts(note));
        Assert.Equal(4, Directory.GetFiles(History).Length);
        var file = File.ReadAllText(Library);
        Assert.DoesNotContain("Note \\\"0\\\"", file);
        Assert.Contains("\"Content\":\"{\\\"content\\\":", file); // quotation marks take two characters, not six
        var loaded = Load();
        Assert.False(loaded.Old);
        Assert.Equal(before, Texts(Assert.Single(loaded.Notes)));
        Assert.Equal(content, loaded.Notes[0].Content);
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void A_version_moved_out_once_has_moved_for_every_copy_and_is_never_written_again()
    {
        var note = Edited("Note", 2); var working = EditorHosting.Clone(note);
        var model = Model(note);
        Save(model);
        Assert.All(working.EditHistory, version => Assert.Null(version.Text.Inside));
        var written = Directory.GetFiles(History).ToDictionary(f => f, File.GetLastWriteTimeUtc);
        note.Title = "Renamed"; note.LastModified = note.LastModified.AddSeconds(1);
        Save(model);
        Assert.Equal(written, Directory.GetFiles(History).ToDictionary(f => f, File.GetLastWriteTimeUtc));
        working.EditHistory[0].Content = "Other";
        Assert.Equal(Old, note.EditHistory[0].Content);
    }

    [Fact]
    public void An_old_library_is_copied_once_before_anything_moves()
    {
        var note = Edited("Note", 3); var before = Texts(note); WriteOld(note); var bytes = File.ReadAllBytes(Library);
        var first = Load();
        Assert.True(first is { Old: true, MayMove: true });
        Assert.Equal(bytes, File.ReadAllBytes(Backup));
        Assert.Equal(before, Texts(first.Notes[0]));
        Save(Model([.. first.Notes]));
        Assert.Equal(before, Texts(Load().Notes[0]));
        File.WriteAllText(Library, "[]"); WriteOld(Edited("Later", 1)); Load();
        Assert.Equal(bytes, File.ReadAllBytes(Backup));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(3)]
    public void Stopping_before_the_library_is_saved_loses_nothing(int moved)
    {
        var note = Edited("Note", 3); var before = Texts(note); WriteOld(note);
        NoteHistoryStore.MoveOut([.. NoteHistoryStore.Inside(Load().Notes).Take(moved)], History, TimeSpan.MaxValue);
        // Stopped here: the library on the disk is still the old one.
        var again = Load();
        Assert.True(again.Old);
        Assert.Equal(before, Texts(again.Notes[0]));
        Save(Model([.. again.Notes]));
        Assert.Equal(before, Texts(Load().Notes[0]));
        Assert.Equal(3, Directory.GetFiles(History).Length);
    }

    [Fact]
    public void Many_versions_move_in_turns_and_each_turn_leaves_a_whole_library()
    {
        var note = Edited("Note", 3); var before = Texts(note);
        for (var left = 2; left >= 0; left--)
        {
            Assert.Equal(left > 0, NoteHistoryStore.MoveOut(NoteHistoryStore.Inside([note]), History, TimeSpan.Zero));
            Assert.Equal(left, NoteHistoryStore.Inside([note]).Count);
            Assert.Equal(before, Texts(note));
        }
    }

    [Fact]
    public void Without_the_copy_nothing_moves()
    {
        WriteOld(Edited("Note", 2)); Directory.CreateDirectory(Backup + ".tmp");
        Assert.True(Load() is { Old: true, MayMove: false });
        Directory.Delete(Backup + ".tmp");
    }

    [Fact]
    public void A_note_saves_even_when_its_versions_cannot_be_written()
    {
        File.WriteAllText(History, "in the way");
        var note = Edited("Note", 2); var before = Texts(note);
        Assert.True(Model(note).TrySaveNotes());
        Assert.Equal(before, Texts(Load().Notes[0]));
        Assert.All(note.EditHistory, version => Assert.NotNull(version.Text.Inside));
    }

    [Theory]
    [InlineData("missing")] [InlineData("empty")] [InlineData("cut")] [InlineData("other")]
    public void A_lost_or_damaged_version_is_unreadable_and_harms_nothing_else(string damage)
    {
        var note = Edited("Note", 3); var before = Texts(note); var model = Model(note);
        Save(model);
        var path = Path.Combine(History, note.EditHistory[1].Text.File!); var bytes = File.ReadAllBytes(path);
        if (damage == "missing") File.Delete(path);
        else if (damage == "other") File.Copy(Path.Combine(History, note.EditHistory[2].Text.File!), path, true);
        else File.WriteAllBytes(path, damage == "empty" ? [] : bytes[..(bytes.Length / 2)]);
        var loaded = Load().Notes[0];
        Assert.Null(loaded.EditHistory[1].Content);
        Assert.Equal([before[0], before[2]], [Texts(loaded)[0], Texts(loaded)[2]]);
        Save(Model(loaded));
        Assert.Equal(3, Load().Notes[0].EditHistory.Count);
        // The same text saved anew mends its file.
        Assert.Equal(Path.GetFileName(path), NoteHistoryStore.Put(History, before[1].Item1!));
        Assert.Equal(before, Texts(Load().Notes[0]));
    }

    [Fact]
    public void Cleaning_up_deletes_only_what_no_version_names()
    {
        var note = Edited("Note", NoteContentSave.MaxHistoryEntries); var model = Model(note);
        Save(model);
        for (var i = 0; i < 5; i++) { NoteContentSave.Apply(note, Modern("More " + i), ScribDoc.Format); note.LastModified = note.LastModified.AddSeconds(1); Save(model); }
        Assert.Equal(Old, note.EditHistory[0].Content);
        var used = note.EditHistory.Select(v => v.Text.File!).ToHashSet();
        Assert.Equal(NoteContentSave.MaxHistoryEntries + 5, Directory.GetFiles(History).Length);
        NoteHistoryStore.Sweep(History, used);
        Assert.Equal(NoteContentSave.MaxHistoryEntries + 5, Directory.GetFiles(History).Length); // too new to judge
        foreach (var file in Directory.GetFiles(History)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
        NoteHistoryStore.Sweep(History, used);
        Assert.Equal(used.Order(), Directory.GetFiles(History).Select(f => Path.GetFileName(f)!).Order());
        Assert.All(note.EditHistory, version => Assert.NotNull(version.Content));
    }

    [Fact]
    public void An_exported_note_carries_its_versions_and_an_import_gives_them_files_again()
    {
        var note = Edited("Note", 3); var before = Texts(note);
        Save(Model(note));
        File.Delete(Path.Combine(History, note.EditHistory[2].Text.File!));
        var package = Path.Combine(_directory, "note.scribnote");
        NoteFileService.SaveNotePackage(package, note, _directory);
        Assert.Equal(3, note.EditHistory.Count);
        Assert.All(note.EditHistory, version => Assert.Null(version.Text.Inside));
        Assert.DoesNotContain("\"File\"", File.ReadAllText(package));
        Directory.Delete(History, true);
        var imported = NoteFileService.ReadNotePackage(package);
        Assert.Equal(before[..2], Texts(imported)); // the lost one is left out
        Save(Model(imported));
        Assert.Equal(before[..2], Texts(Load().Notes[0]));
    }

    [Fact]
    public void A_file_name_from_outside_never_leaves_the_history_folder()
    {
        File.WriteAllText(Path.Combine(_directory, "secret.gz"), "x");
        var entry = JsonSerializer.Deserialize<NoteEditHistoryEntry>("""{"File":"../secret.gz"}""")!;
        entry.Text.Folder = History;
        Assert.Null(entry.Content);
    }
}
