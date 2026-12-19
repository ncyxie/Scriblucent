using System.Reflection;
using Scriblucent.Library;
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
