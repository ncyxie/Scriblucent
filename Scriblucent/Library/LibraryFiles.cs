using System.IO;
using System.Text.Json;

namespace Scriblucent.Library;

/// <summary>Reading a library's file, off the screen's thread.</summary>
internal static class LibraryFiles
{
    /// <summary>How long what is deleted stays in the trash.</summary>
    internal const int TrashDays = 30;

    /// <summary>What the file holds, in today's format or as the bare list it once was; null when
    /// there is none. One that is neither is kept aside, and the error says so.</summary>
    internal static LibraryFile<TDocument>? Read<TDocument, TItem>(LibraryKind<TDocument, TItem> kind, string folder)
        where TDocument : class, ILibraryDocument where TItem : LibraryItemViewModel<TDocument>
    {
        var path = Path.Combine(folder, kind.FileName);
        using var stream = Open(path);
        if (stream is null) return kind.ReadOlderFile(folder);
        try
        {
            if (kind.ReadStore(stream) is not { } store) return List();
            // Deleted ones that an older app left among the rest.
            store.Trash.AddRange(store.Items.Where(document => document is { IsDeleted: true }));
            return store with { Items = store.Items.Where(document => document is { IsDeleted: false }).ToList() };
        }
        catch (JsonException storeError)
        {
            try { return List(); }
            catch (JsonException)
            {
                KeepAside(path);
                throw storeError;
            }
        }

        LibraryFile<TDocument> List()
        {
            stream.Position = 0;
            return new(JsonSerializer.Deserialize<List<TDocument>>(stream) ?? throw new JsonException($"{kind.FileName} contains null."), [], null, null);
        }
    }

    /// <summary>File.Exists returns false for some access errors, which would make an unreadable
    /// library look like a new empty one: only a missing file is no file. A save, an antivirus scan or
    /// a cloud sync can hold it for a moment; that is waited out, and then said.</summary>
    internal static FileStream? Open(string path)
    {
        for (var attempt = 1; ; attempt++)
            try { return File.OpenRead(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < 3) { Thread.Sleep(150); }
    }

    /// <summary>A copy of a file that could not be read, beside it.</summary>
    internal static string? KeepAside(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path) ?? string.Empty;
            var baseName = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            // Read at every start until it is mended: one copy of it is enough.
            foreach (var copy in Directory.EnumerateFiles(directory, $"{baseName}.corrupt-*{extension}"))
                if (new FileInfo(copy).Length == new FileInfo(path).Length && Hash(copy).SequenceEqual(Hash(path))) return copy;

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

            var backupPath = Path.Combine(directory, $"{baseName}.corrupt-{stamp}{extension}");
            var suffix = 2;
            while (File.Exists(backupPath))
            {
                backupPath = Path.Combine(directory, $"{baseName}.corrupt-{stamp}-{suffix}{extension}");
                suffix++;
            }

            File.Copy(path, backupPath, overwrite: false);
            return backupPath;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] Hash(string path)
    {
        using var file = File.OpenRead(path);
        return System.Security.Cryptography.SHA256.HashData(file);
    }
}
