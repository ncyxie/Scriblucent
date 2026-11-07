using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Scriblucent.Services.Import;

/// <summary>A vault Obsidian has opened on this computer.</summary>
internal sealed record ObsidianVaultInfo(string Path, string Name, DateTime? LastOpened);

/// <summary>One Markdown note in a vault.</summary>
internal sealed class VaultNote
{
    /// <summary>The path inside the vault, with / between folders.</summary>
    public required string RelativePath { get; init; }
    public required string FullPath { get; init; }
    public required string Text { get; init; }
    public required string FileHash { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required DateTime ModifiedUtc { get; init; }
    public required IReadOnlyList<MarkdownFrontMatter.Property> Properties { get; init; }
    /// <summary>The note's name: its file name without .md.</summary>
    public string Name => System.IO.Path.GetFileNameWithoutExtension(RelativePath);
    /// <summary>The folder inside the vault ("" at its top).</summary>
    public string Folder => RelativePath.Contains('/') ? RelativePath[..RelativePath.LastIndexOf('/')] : string.Empty;
}

/// <summary>
/// An Obsidian vault, read and never changed: its notes, its other files, and links between them
/// resolved the way Obsidian resolves them.
/// </summary>
internal sealed class ObsidianVault
{
    public string Root { get; }
    /// <summary>Obsidian's "strict line breaks" setting is off: one line break starts a new line.</summary>
    public bool NewLineBreaks { get; }
    public IReadOnlyList<VaultNote> Notes { get; }
    private readonly Dictionary<string, VaultNote> _notesByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<VaultNote>> _notesByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<VaultNote>> _notesByAlias = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _filesByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _filesByName = new(StringComparer.OrdinalIgnoreCase);

    private ObsidianVault(string root, bool newLineBreaks, List<VaultNote> notes, List<string> files)
    {
        Root = root; NewLineBreaks = newLineBreaks; Notes = notes;
        foreach (var note in notes)
        {
            _notesByPath[WithoutExtension(note.RelativePath)] = note;
            Add(_notesByName, note.Name, note);
            foreach (var alias in MarkdownFrontMatter.Aliases(note.Properties)) Add(_notesByAlias, alias, note);
        }
        foreach (var file in files)
        {
            _filesByPath[file] = file;
            Add(_filesByName, System.IO.Path.GetFileName(file), file);
        }
    }

    private static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
    {
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        list.Add(value);
    }

    /// <summary>The vaults Obsidian lists on this computer, most recently opened first.</summary>
    internal static IReadOnlyList<ObsidianVaultInfo> Known()
    {
        var list = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obsidian", "obsidian.json");
        var vaults = new List<ObsidianVaultInfo>();
        try
        {
            if (!File.Exists(list)) return vaults;
            using var json = JsonDocument.Parse(File.ReadAllText(list));
            if (!json.RootElement.TryGetProperty("vaults", out var entries) || entries.ValueKind != JsonValueKind.Object) return vaults;
            foreach (var entry in entries.EnumerateObject())
            {
                if (!entry.Value.TryGetProperty("path", out var path) || path.GetString() is not { Length: > 0 } folder || !IsVault(folder)) continue;
                DateTime? opened = entry.Value.TryGetProperty("ts", out var ts) && ts.TryGetInt64(out var ms)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null;
                vaults.Add(new ObsidianVaultInfo(folder, System.IO.Path.GetFileName(folder.TrimEnd('\\', '/')), opened));
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
        return vaults.OrderByDescending(v => v.LastOpened ?? DateTime.MinValue).ToList();
    }

    /// <summary>A folder Obsidian opened as a vault, or any folder holding Markdown notes.</summary>
    internal static bool IsVault(string folder)
        => Directory.Exists(folder) && (Directory.Exists(Path.Combine(folder, ".obsidian"))
            || SafeFiles(folder).Any(file => file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Reads every note in the vault (its settings, hidden folders and its trash are skipped).</summary>
    internal static ObsidianVault Open(string folder, CancellationToken cancellation = default)
    {
        var root = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var notes = new List<VaultNote>();
        var files = new List<string>();
        foreach (var path in SafeFiles(root))
        {
            cancellation.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) { files.Add(relative); continue; }
            var bytes = File.ReadAllBytes(path);
            var text = NoteFileService.ReadTextFileWithFallback(path);
            var info = new FileInfo(path);
            notes.Add(new VaultNote
            {
                RelativePath = relative, FullPath = path, Text = text,
                FileHash = Convert.ToHexString(SHA256.HashData(bytes)),
                CreatedUtc = info.CreationTimeUtc, ModifiedUtc = info.LastWriteTimeUtc,
                Properties = MarkdownFrontMatter.Split(text).Properties
            });
        }
        notes.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        return new ObsidianVault(root, !StrictLineBreaks(root), notes, files);
    }

    private static IEnumerable<string> SafeFiles(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };
        // Folders whose names start with a dot (.obsidian, .trash, .git) are not part of the notes.
        return Directory.EnumerateFiles(root, "*", options)
            .Where(path => !Path.GetRelativePath(root, path).Split('\\', '/').Any(part => part.StartsWith('.')));
    }

    private static bool StrictLineBreaks(string root)
    {
        try
        {
            var settings = Path.Combine(root, ".obsidian", "app.json");
            if (!File.Exists(settings)) return false;
            using var json = JsonDocument.Parse(File.ReadAllText(settings));
            return json.RootElement.TryGetProperty("strictLineBreaks", out var strict) && strict.ValueKind == JsonValueKind.True;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The note a link names: a path relative to the linking note or the vault, the end
    /// of a path, a name or an alias. Several notes of one name: the nearest one.</summary>
    internal VaultNote? ResolveNote(string target, VaultNote from)
    {
        var path = Clean(target);
        if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) path = path[..^3];
        if (path.Length == 0) return null;
        if (Relative(from.Folder, path) is { } relative && _notesByPath.TryGetValue(relative, out var note)) return note;
        if (_notesByPath.TryGetValue(path, out note)) return note;
        if (path.Contains('/'))
        {
            var ending = "/" + path;
            var matches = Notes.Where(n => WithoutExtension(n.RelativePath).EndsWith(ending, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 0) return Nearest(matches, n => n.Folder, n => n.RelativePath, from);
        }
        else if (_notesByName.TryGetValue(path, out var named)) return Nearest(named, n => n.Folder, n => n.RelativePath, from);
        return _notesByAlias.TryGetValue(path, out var aliased) ? Nearest(aliased, n => n.Folder, n => n.RelativePath, from) : null;
    }

    /// <summary>The full path of the file (a picture or attachment) a link names, if it exists.</summary>
    internal string? ResolveFile(string target, VaultNote from)
    {
        var path = Clean(target);
        if (path.Length == 0) return null;
        string? found = null;
        if (Relative(from.Folder, path) is { } relative && _filesByPath.TryGetValue(relative, out var file)) found = file;
        else if (_filesByPath.TryGetValue(path, out file)) found = file;
        else if (path.Contains('/'))
        {
            var ending = "/" + path;
            var matches = _filesByPath.Keys.Where(f => f.EndsWith(ending, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 0) found = Nearest(matches, Folder, f => f, from);
        }
        else if (_filesByName.TryGetValue(path, out var named)) found = Nearest(named, Folder, f => f, from);
        return found is null ? null : Path.Combine(Root, found.Replace('/', Path.DirectorySeparatorChar));
    }

    private static T Nearest<T>(List<T> candidates, Func<T, string> folder, Func<T, string> path, VaultNote from)
        => candidates.OrderBy(c => string.Equals(folder(c), from.Folder, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(c => path(c).Length).ThenBy(c => path(c), StringComparer.OrdinalIgnoreCase).First();

    private static string Folder(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty;

    private static string Clean(string target)
    {
        var path = target.Trim().Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path.TrimStart('/');
    }

    private static string WithoutExtension(string relative)
        => relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? relative[..^3] : relative;

    // folder + a path that may climb with "..": null when it leaves the vault.
    private static string? Relative(string folder, string path)
    {
        if (!path.Contains('/') && folder.Length == 0) return null;
        var parts = new List<string>(folder.Length == 0 ? [] : folder.Split('/'));
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); }
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }
}
