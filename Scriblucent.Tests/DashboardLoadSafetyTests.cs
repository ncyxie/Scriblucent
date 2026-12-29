using System.IO;
using System.Reflection;
using System.Text.Json;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

public class DashboardLoadSafetyTests
{
    [Theory]
    [InlineData(EditorDocumentKind.Flashcards, "{ invalid json")]
    [InlineData(EditorDocumentKind.MindMap, "{ invalid json")]
    [InlineData(EditorDocumentKind.Quiz, "{ invalid json")]
    [InlineData(EditorDocumentKind.Flashcards, "null")]
    [InlineData(EditorDocumentKind.MindMap, "null")]
    [InlineData(EditorDocumentKind.Quiz, "null")]
    [InlineData(EditorDocumentKind.Note, "{ invalid json")]
    [InlineData(EditorDocumentKind.Note, "null")]
    public void InvalidDashboardFile_DoesNotBecomeAnEmptyLibrary(EditorDocumentKind kind, string invalidJson)
    {
        var path = NewFile(kind, "load");
        File.WriteAllText(path, invalidJson);

        try
        {
            var error = Assert.ThrowsAny<Exception>(() => Read(kind, path));
            Assert.NotNull(error);
            Assert.Equal(invalidJson, File.ReadAllText(path));
            var backup = Directory.GetFiles(
                Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + ".corrupt-*" + Path.GetExtension(path));
            Assert.NotEmpty(backup);
            Assert.Equal(invalidJson, File.ReadAllText(backup[0]));
            // The next starts find it as it is: no more copies of the same.
            Assert.ThrowsAny<Exception>(() => Read(kind, path)); Assert.Equal(backup, Copies());
            File.WriteAllText(path, invalidJson + " "); Assert.ThrowsAny<Exception>(() => Read(kind, path)); Assert.Equal(backup.Length + 1, Copies().Length);
            string[] Copies() => Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".corrupt-*" + Path.GetExtension(path));
        }
        finally
        {
            DeleteCorruptCopies(path);
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
    }

    [Theory]
    [InlineData(EditorDocumentKind.Flashcards)]
    [InlineData(EditorDocumentKind.MindMap)]
    [InlineData(EditorDocumentKind.Quiz)]
    [InlineData(EditorDocumentKind.Note)]
    public void LegacyArrayDashboardFile_StillLoads(EditorDocumentKind kind)
    {
        var path = NewFile(kind, "legacy");
        File.WriteAllText(path, "[]");

        try
        {
            Assert.NotNull(Read(kind, path));
        }
        finally
        {
            DeleteCorruptCopies(path);
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
    }

    [Theory]
    [InlineData(EditorDocumentKind.Flashcards)]
    [InlineData(EditorDocumentKind.MindMap)]
    [InlineData(EditorDocumentKind.Quiz)]
    [InlineData(EditorDocumentKind.Note)]
    public void LockedDashboardFile_IsAnErrorRatherThanAnEmptyLibrary(EditorDocumentKind kind)
    {
        var path = NewFile(kind, "locked");
        File.WriteAllText(path, "[]");

        try
        {
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var error = Assert.ThrowsAny<Exception>(() => Read(kind, path));
                Assert.IsAssignableFrom<IOException>(error);
            }

            Assert.Equal("[]", File.ReadAllText(path));
        }
        finally
        {
            DeleteCorruptCopies(path);
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
    }

    /// <summary>What was in the trash too long goes at start, before the notes are in the list: saved then, the
    /// file held no notes at all, and nothing wrote them back.</summary>
    [Fact]
    public void Old_trash_emptied_at_start_never_saves_a_library_without_its_notes() => PageActionsTests.Run((vm, _) =>
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        object? Call(string name, object? on, params object?[] given) => typeof(MainViewModel).GetMethod(name, flags)!.Invoke(on, given);
        var path = Path.Combine(vm.PersistenceDirectoryOverride!, "notes.json"); Directory.CreateDirectory(vm.PersistenceDirectoryOverride!);
        NotesStoreData OnDisk() => JsonSerializer.Deserialize<NotesStoreData>(File.ReadAllText(path))!;
        var old = new NoteDocument { Title = "Old", IsDeleted = true, DeletedAt = DateTime.UtcNow.AddDays(-LibraryFiles.TrashDays - 1) };
        var fresh = new NoteDocument { Title = "Fresh", IsDeleted = true, DeletedAt = DateTime.UtcNow.AddDays(-1) };
        File.WriteAllText(path, JsonSerializer.Serialize(new NotesStoreData { Notes = [new() { Title = "One" }, new() { Title = "Two", ParentNoteId = old.Id }], TrashedNotes = [old, fresh] }));

        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var read = Call("ReadNotesFromDisk", null, path)!;
        Call("ApplyLoadedNotes", vm, read);
        vm.SaveNotes(); // whoever asks while they are still being read
        vm.FinishSaving(TimeSpan.FromSeconds(5));
        Assert.Equal(2, OnDisk().Notes.Count);

        Call("CommitLoadedNotes", vm, read.GetType().GetProperty("Docs")!.GetValue(read));
        vm.FinishSaving(TimeSpan.FromSeconds(5));
        Assert.Equal(["One", "Two"], OnDisk().Notes.Select(note => note.Title).Order());
        Assert.All(OnDisk().Notes, note => Assert.Null(note.ParentNoteId));
        Assert.Equal("Fresh", Assert.Single(OnDisk().TrashedNotes).Title);
    });

    /// <summary>Each in a folder of its own, under the name its library reads.</summary>
    private static string NewFile(EditorDocumentKind kind, string what)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"scriblucent-{what}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, kind switch { EditorDocumentKind.Flashcards => "flashcard-sets.json", EditorDocumentKind.MindMap => "mind-maps.json", EditorDocumentKind.Quiz => "quizzes.json", _ => "notes.json" });
    }

    private static object? Read(EditorDocumentKind kind, string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        if (kind == EditorDocumentKind.Flashcards) return LibraryFiles.Read(new FlashcardKind(), folder);
        if (kind == EditorDocumentKind.MindMap) return LibraryFiles.Read(new MindMapKind(), folder);
        if (kind == EditorDocumentKind.Quiz) return LibraryFiles.Read(new QuizKind(), folder);
        var reader = typeof(MainViewModel).GetMethod("ReadNotesFromDisk", BindingFlags.NonPublic | BindingFlags.Static)!;
        try { return reader.Invoke(null, [path]); }
        catch (TargetInvocationException error) { throw error.InnerException!; }
    }

    private static void DeleteCorruptCopies(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
            return;

        var pattern = Path.GetFileNameWithoutExtension(path) + ".corrupt-*" + Path.GetExtension(path);
        foreach (var backup in Directory.GetFiles(directory, pattern))
            File.Delete(backup);
    }
}
