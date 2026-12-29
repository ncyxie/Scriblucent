using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

public sealed class NoteTextStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Scriblucent-history-tests", Guid.NewGuid().ToString("N"))).FullName;
    private string Library => Path.Combine(_directory, "notes.json");
    private string Backup => Path.Combine(_directory, "notes.before-history.json");
    private string History => Path.Combine(_directory, NoteTextStore.HistoryFolderName);
    private string TextFolder => Path.Combine(_directory, NoteTextStore.TextFolderName);
    public void Dispose()
    {
        Unhindered(() => Directory.Delete(_directory, recursive: true));
    }

    /// <summary>A save goes on indexing the texts for search a moment longer.</summary>
    private static void Unhindered(Action act)
    {
        for (var i = 0; ; i++)
            try { act(); return; }
            catch (IOException) when (i < 100) { Thread.Sleep(50); }
    }

    private const string Old = "b2xkIHJ0Zg==";
    private static string Modern(string text) => ScribDoc.Serialize(ScribDoc.Doc([new JsonObject
        { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) }]));

    /// <summary>A note saved again and again from an old one, as the editor does it.</summary>
    private static NoteDocument Edited(string name, int times)
    {
        var note = new NoteDocument { Title = name, Content = Old };
        for (var i = 0; i < times; i++) note.Store(Modern($"{name} \"{i}\" ąčęėįšųūž 😀 </b>&"), ScribDoc.Format);
        return note;
    }

    private MainViewModel Model(params NoteDocument[] notes)
    {
        var model = new MainViewModel(new AppSettings(), false, false) { PersistenceDirectoryOverride = _directory };
        foreach (var note in notes) model.Notes.Items.Add(new NoteCardViewModel(note));
        return model;
    }

    private static int Inside(IEnumerable<NoteDocument> notes) => NoteTextStore.Inside(notes).Count + NoteTextStore.HistoryInside(notes).Count;

    /// <summary>Saves until every text has moved: one save moves what it has time for.</summary>
    private static void Save(MainViewModel model)
    {
        Assert.True(model.Notes.TrySave());
        for (var i = 0; i < 100 && Inside(model.Notes.Items.Select(n => n.Document)) > 0; i++)
        {
            model.Notes.Items[0].Document.LastModified = model.Notes.Items[0].Document.LastModified.AddSeconds(1);
            Assert.True(model.Notes.TrySave());
        }
        Assert.Equal(0, Inside(model.Notes.Items.Select(n => n.Document)));
    }

    /// <summary>The library as the app before this one wrote it.</summary>
    private void WriteOld(params NoteDocument[] notes) => File.WriteAllText(Library, JsonSerializer.Serialize(new NotesStoreData { Notes = [.. notes] }));

    private (List<NoteDocument> Notes, bool Old, bool MayMove) Load()
    {
        var notes = Model().Notes; LibraryFile<NoteDocument> file;
        try { file = (LibraryFile<NoteDocument>)typeof(NotesLibrary).GetMethod("ReadFile", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(notes, [_directory])!; }
        catch (TargetInvocationException error) { throw error.InnerException!; }
        return ([.. file.Items], file.Migrated, (bool)typeof(NotesLibrary).GetField("_textsMayMove", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(notes)!);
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
        Assert.Single(Directory.GetFiles(TextFolder));
        var file = File.ReadAllText(Library);
        Assert.DoesNotContain("Note \\\"", file);
        Assert.Contains("\"ContentFile\":", file);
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
    public void A_notes_length_is_known_without_reading_its_text()
    {
        var note = new NoteDocument { Title = "Long", ContentFormat = ScribDoc.Format, Content = Modern(string.Concat(Enumerable.Repeat("ąčę 😀 word ", 30_000))) };
        var small = new NoteDocument { Title = "Small", ContentFormat = ScribDoc.Format, Content = Modern("ąčę") };
        int length = note.Content.Length, smallLength = small.Content.Length;
        Assert.True(length > ScribDoc.LongLength);
        Assert.Equal((length, smallLength), (note.Text.Length, small.Text.Length));
        Save(Model(note, small));
        var saved = Load().Notes;
        Assert.Equal([length, smallLength], saved.Select(n => n.Text.KnownLength!.Value));

        // A library saved before lengths were: each file tells its own, and the next save keeps it.
        File.WriteAllText(Library, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Library), "\"ContentLength\": ?\\d+,?", ""));
        var older = Load().Notes;
        Assert.All(older, n => Assert.Null(n.Text.KnownLength));
        Assert.Equal([length, smallLength], older.Select(n => n.Text.Length));
        Assert.True(ScribDoc.IsLong(older[0])); Assert.False(ScribDoc.IsLong(older[1]));
        Assert.Contains($"\"ContentLength\":{length}", JsonSerializer.Serialize(older[0]));

        // The files themselves are not needed once the length is known, and one that is lost has none.
        Directory.Delete(TextFolder, recursive: true);
        Assert.Equal(length, saved[0].Text.Length);
        Assert.Equal(0, Load().Notes[0].Text.Length);
        saved[0].Content = "new";
        Assert.Equal(3, saved[0].Text.Length);
        Assert.DoesNotContain("ContentLength", JsonSerializer.Serialize(saved[0]));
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
        NoteTextStore.MoveOut([.. NoteTextStore.HistoryInside(Load().Notes).Take(moved)], History, long.MaxValue);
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
            Assert.Equal(left > 0, NoteTextStore.MoveOut(NoteTextStore.HistoryInside([note]), History, 0));
            Assert.Equal(left, NoteTextStore.HistoryInside([note]).Count);
            Assert.Equal(before, Texts(note));
        }
    }

    [Fact]
    public void Without_the_copy_nothing_moves()
    {
        WriteOld(Edited("Note", 2)); Directory.CreateDirectory(Backup + ".tmp");
        Assert.True(Load() is { Old: false, MayMove: false });
        Directory.Delete(Backup + ".tmp");
    }

    [Fact]
    public void A_note_saves_even_when_its_versions_cannot_be_written()
    {
        File.WriteAllText(History, "in the way");
        var note = Edited("Note", 2); var before = Texts(note);
        Assert.True(Model(note).Notes.TrySave());
        Assert.Equal(before, Texts(Load().Notes[0]));
        Assert.All(note.EditHistory, version => Assert.NotNull(version.Text.Inside));
        // What stays inside takes two characters for a quotation mark, not six.
        Assert.Contains("\"Content\":\"{\\\"content\\\":", File.ReadAllText(Library));
    }

    [Theory]
    [InlineData("missing")] [InlineData("empty")] [InlineData("cut")] [InlineData("other")]
    public void A_lost_or_damaged_version_is_unreadable_and_harms_nothing_else(string damage)
    {
        var note = Edited("Note", 3); var before = Texts(note); var model = Model(note);
        Save(model);
        var path = Path.Combine(History, note.EditHistory[1].Text.File!); var bytes = File.ReadAllBytes(path);
        if (damage == "missing") File.Delete(path);
        else if (damage == "other")
        {
            File.Copy(Path.Combine(History, note.EditHistory[2].Text.File!), path, true);
            // A copy takes the time along, and both may have been written in the same instant.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        }
        else File.WriteAllBytes(path, damage == "empty" ? [] : bytes[..(bytes.Length / 2)]);
        var loaded = Load().Notes[0];
        Assert.Null(loaded.EditHistory[1].Content);
        Assert.Equal([before[0], before[2]], [Texts(loaded)[0], Texts(loaded)[2]]);
        Save(Model(loaded));
        Assert.Equal(3, Load().Notes[0].EditHistory.Count);
        // The same text saved anew mends its file.
        Assert.Equal(Path.GetFileName(path), NoteTextStore.Put(History, before[1].Item1!));
        Assert.Equal(before, Texts(Load().Notes[0]));
    }

    [Fact]
    public void Cleaning_up_deletes_only_what_no_version_names()
    {
        var note = Edited("Note", DocumentHistory.MaxVersions); var model = Model(note);
        Save(model);
        for (var i = 0; i < 5; i++) { note.Store(Modern("More " + i), ScribDoc.Format); note.LastModified = note.LastModified.AddSeconds(1); Save(model); }
        Assert.Equal(Old, note.EditHistory[0].Content);
        var used = note.EditHistory.Select(v => v.Text.File!).ToHashSet();
        Assert.Equal(DocumentHistory.MaxVersions + 5, Directory.GetFiles(History).Length);
        NoteTextStore.Sweep(History, used);
        Assert.Equal(DocumentHistory.MaxVersions + 5, Directory.GetFiles(History).Length); // too new to judge
        foreach (var file in Directory.GetFiles(History)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
        NoteTextStore.Sweep(History, used);
        Assert.Equal(used.Order(), Directory.GetFiles(History).Select(f => Path.GetFileName(f)!).Order());
        Assert.All(note.EditHistory, version => Assert.NotNull(version.Content));
    }

    [Fact]
    public void An_exported_note_carries_its_versions_and_an_import_gives_them_files_again()
    {
        var note = Edited("Note", 3); var before = Texts(note); var content = note.Content;
        Save(Model(note));
        // Lost while nothing holds its text: a version still held would still be carried.
        var saved = Load().Notes[0];
        File.Delete(Path.Combine(History, saved.EditHistory[2].Text.File!));
        var package = Path.Combine(_directory, "note.scribnote");
        NoteFileService.SaveNotePackage(package, saved, _directory);
        Assert.Equal(3, saved.EditHistory.Count);
        Assert.All(saved.EditHistory, version => Assert.Null(version.Text.Inside));
        Assert.DoesNotContain("\"File\"", File.ReadAllText(package));
        Assert.DoesNotContain("\"ContentFile\"", File.ReadAllText(package));
        Assert.Null(saved.Text.Inside);
        Directory.Delete(History, true);
        Directory.Delete(TextFolder, true);
        var imported = NoteFileService.ReadNotePackage(package);
        Assert.Equal(before[..2], Texts(imported)); // the lost one is left out
        Assert.Equal(content, imported.Content);
        Save(Model(imported));
        Assert.Equal(before[..2], Texts(Load().Notes[0]));
    }

    [Fact]
    public void A_file_name_from_outside_never_leaves_the_history_folder()
    {
        File.WriteAllText(Path.Combine(_directory, "secret.gz"), "x");
        var entry = JsonSerializer.Deserialize<DocumentVersion>("""{"File":"../secret.gz"}""")!;
        entry.Text.Folder = History;
        Assert.Null(entry.Content);
    }

    [Fact]
    public void A_save_moves_the_note_text_out_and_every_copy_reads_it_back()
    {
        var note = new NoteDocument { Title = "Note", Content = Modern("Long \"text\" ąčę 😀"), ContentFormat = ScribDoc.Format };
        var content = note.Content; var working = EditorHosting.Clone(note);
        Save(Model(note));
        Assert.Null(note.Text.Inside);
        Assert.Same(note.Text, working.Text);
        Assert.Equal(content, note.Content);
        Assert.Equal(content, NoteTextStore.Read(TextFolder, note.Text.File));
        Assert.DoesNotContain("Long", File.ReadAllText(Library));
        var loaded = Assert.Single(Load().Notes);
        Assert.Null(loaded.Text.Inside);
        Assert.Equal(content, loaded.Content);
        Assert.Equal(NoteContentStatus.Ready, NoteContentReader.Read(loaded).Status);
    }

    [Fact]
    public void Notes_with_one_text_share_one_file_and_a_change_makes_a_new_one()
    {
        var text = Modern("Shared");
        var notes = Enumerable.Range(0, 3).Select(i => new NoteDocument { Title = $"Copy {i}", Content = text, ContentFormat = ScribDoc.Format }).ToArray();
        var model = Model(notes);
        Save(model);
        Assert.Single(Directory.GetFiles(TextFolder));
        Assert.All(notes, note => Assert.Equal(notes[0].Text.File, note.Text.File));
        notes[1].Store(Modern("Changed"), ScribDoc.Format); notes[1].LastModified = notes[1].LastModified.AddSeconds(1);
        Save(model);
        Assert.Equal(2, Directory.GetFiles(TextFolder).Length);
        Assert.Equal(text, notes[0].Content);
        Assert.Equal(text, notes[1].EditHistory.Single().Content);
    }

    [Fact]
    public void An_old_library_keeps_its_previews_and_its_copy()
    {
        var note = new NoteDocument { Title = "Note", Content = Modern("Old text"), ContentFormat = ScribDoc.Format };
        var stale = new NoteDocument { Title = "Stale", Content = Modern("Changed elsewhere"), ContentFormat = ScribDoc.Format };
        var oldHash = typeof(NotePreviewService).GetMethod("SourceHash", BindingFlags.NonPublic | BindingFlags.Static, [typeof(NoteDocument), typeof(string)])!;
        note.CardPreview = new NotePreviewSnapshot { Version = NotePreviewService.Version, Text = "Old text", SourceHash = (string)oldHash.Invoke(null, [note, note.Content])! };
        stale.CardPreview = new NotePreviewSnapshot { Version = NotePreviewService.Version, Text = "Before", SourceHash = (string)oldHash.Invoke(null, [stale, Modern("Before")])! };
        WriteOld(note, stale); var bytes = File.ReadAllBytes(Library);
        var loaded = Load();
        Assert.True(loaded is { Old: true, MayMove: true });
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_directory, "notes.before-text.json")));
        Assert.False(File.Exists(Backup)); // no versions to keep apart
        Assert.Equal(NotePreviewService.SourceHash(loaded.Notes[0]), loaded.Notes[0].CardPreview!.SourceHash);
        Assert.NotEqual(NotePreviewService.SourceHash(loaded.Notes[1]), loaded.Notes[1].CardPreview!.SourceHash);
        Save(Model([.. loaded.Notes]));
        var moved = Load().Notes[0];
        Assert.Null(moved.Text.Inside);
        Assert.Equal(NotePreviewService.SourceHash(moved), moved.CardPreview!.SourceHash);
    }

    /// <summary>Beta 4 does not know that texts have files: it saves the notes without the files' names.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Texts_whose_names_an_older_app_dropped_are_set_aside_not_cleared(bool wroteSomething)
    {
        var notes = new[] { new NoteDocument { Title = "A", Content = Modern("Long work"), ContentFormat = ScribDoc.Format }, new NoteDocument { Title = "B", Content = Modern("More"), ContentFormat = ScribDoc.Format } };
        Save(Model(notes)); var files = Directory.GetFiles(TextFolder).Select(Path.GetFileName).Order().ToArray(); Assert.Equal(2, files.Length);
        Load(); Assert.Equal([TextFolder], Directory.GetDirectories(_directory, "NotesText*")); // as they are, nothing is set aside

        WriteOld(new NoteDocument { Title = "A", Content = wroteSomething ? Modern("New") : "", ContentFormat = ScribDoc.Format }, new NoteDocument { Title = "B" });
        Load();
        var aside = Assert.Single(Directory.GetDirectories(_directory, "NotesText*"));
        Assert.NotEqual(TextFolder, aside);
        Assert.Equal(files, Directory.GetFiles(aside).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("missing")] [InlineData("cut")]
    public void A_lost_or_damaged_text_opens_as_unreadable_and_keeps_its_name(string damage)
    {
        var note = new NoteDocument { Title = "Note", Content = Modern("Text"), ContentFormat = ScribDoc.Format };
        Save(Model(note));
        var path = Path.Combine(TextFolder, note.Text.File!);
        Unhindered(() => { if (damage == "missing") File.Delete(path); else File.WriteAllBytes(path, File.ReadAllBytes(path)[..10]); });
        var loaded = Load().Notes[0];
        Assert.Null(loaded.Text.Read());
        Assert.Equal(NoteContentStatus.Unreadable, NoteContentReader.Read(loaded).Status);
        loaded.Title = "Renamed";
        Assert.True(Model(loaded).Notes.TrySave());
        Assert.Equal(Path.GetFileName(path), Load().Notes[0].Text.File);
    }

    [Fact]
    public void Search_finds_a_word_deep_inside_a_saved_note_and_only_there()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var filler = string.Join(' ', Enumerable.Repeat("filler", 400));
                var deep = new NoteDocument { Title = "Deep", Content = Modern(filler + " Žebrų perėja"), ContentFormat = ScribDoc.Format };
                var other = new NoteDocument { Title = "Other", Content = Modern(filler), ContentFormat = ScribDoc.Format };
                var model = Model(deep, other);
                Assert.True(model.Notes.TrySave());
                Assert.Null(deep.Text.Inside);
                List<string> Shown() => [.. model.Notes.View.Cast<NoteCardViewModel>().Select(note => note.Title)];
                model.Notes.SearchQuery = "žEBRŲ";
                Until(() => Shown().SequenceEqual(["Deep"]));
                model.Notes.SearchQuery = "other";
                Until(() => Shown().SequenceEqual(["Other"]));
                model.Notes.SearchQuery = "filler žebrų nowhere";
                Until(() => Shown().Count == 0);
            }
            catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        static void Until(Func<bool> condition)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "Search did not settle on what was expected.");
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
                Dispatcher.PushFrame(frame);
                timer.Stop();
            }
        }
    }
}
