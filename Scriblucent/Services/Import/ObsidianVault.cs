using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.Import;

/// <summary>A vault Obsidian has opened on this computer.</summary>
internal sealed record ObsidianVaultInfo(string Path, string Name, DateTime? LastOpened);

/// <summary>One Markdown note in a vault.</summary>
internal sealed class VaultNote : ImportPage
{
    /// <summary>The path inside the vault, with / between folders.</summary>
    public required string RelativePath { get; init; }
    public required string FullPath { get; init; }
    public required string Text { get; init; }
    public required IReadOnlyList<MarkdownFrontMatter.Property> Properties { get; init; }
    /// <summary>The folder inside the vault ("" at its top).</summary>
    public string Folder => RelativePath.Contains('/') ? RelativePath[..RelativePath.LastIndexOf('/')] : string.Empty;
}

/// <summary>
/// An Obsidian vault, read and never changed: its notes, its other files, and links between them
/// resolved the way Obsidian resolves them.
/// </summary>
internal sealed partial class ObsidianVault : ImportSource
{
    public string Root { get; }
    /// <summary>Obsidian's "strict line breaks" setting is off: one line break starts a new line.</summary>
    public IReadOnlyList<VaultNote> Notes { get; }
    private readonly Dictionary<string, VaultNote> _notesByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<VaultNote>> _notesByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<VaultNote>> _notesByAlias = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _filesByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _filesByName = new(StringComparer.OrdinalIgnoreCase);

    private ObsidianVault(string root, bool newLineBreaks, IReadOnlyList<VaultNote> notes, IEnumerable<string> files)
    {
        Root = root; NewLineBreaks = newLineBreaks; Notes = notes;
        foreach (var note in notes)
        {
            _notesByPath[WithoutExtension(note.RelativePath)] = note;
            Add(_notesByName, note.Title, note);
            foreach (var alias in MarkdownFrontMatter.Aliases(note.Properties)) Add(_notesByAlias, alias, note);
        }
        foreach (var file in files)
        {
            _filesByPath[file] = file;
            Add(_filesByName, System.IO.Path.GetFileName(file), file);
        }
        foreach (var note in notes.Where(note => note.Folder.Length > 0))
        {
            note.Group = note.Folder.Split('/')[0];
            note.Parent = FolderPage(note.Folder) is { } page && page != note ? page : FolderPage(FolderOf(note.Folder));
        }
    }

    // ---- as a source of an import ----

    internal override string Origin => "obsidian:" + Root + "|";
    internal override IReadOnlyList<ImportPage> Pages => Notes;
    internal override bool NewLineBreaks { get; }
    internal override bool IsObsidian => true;

    internal override ImportedText Convert(ImportPage page, IImportContext context) => MarkdownScribDoc.Convert(((VaultNote)page).Text, context);
    internal override ImportPage? FindPage(string target, ImportPage from) => ResolveNote(target, (VaultNote)from);
    internal override ImportFile? FindFile(string target, ImportPage from)
        => ResolveFile(target, (VaultNote)from) is { } path ? new(System.IO.Path.GetFileName(path), new FileInfo(path).Length, () => File.OpenRead(path)) : null;

    /// <summary>obsidian://open?vault=…&amp;file=… opens the note its file names.</summary>
    internal override ImportPage? FindAddress(string address, ImportPage from)
        => address.StartsWith("obsidian:", StringComparison.OrdinalIgnoreCase) && FileInAddress().Match(address) is { Success: true } file
            ? FindPage(Uri.UnescapeDataString(file.Groups[1].Value), from) : null;

    [GeneratedRegex(@"[?&]file=([^&]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FileInAddress();

    /// <summary>A heading, by its text without what a link leaves out of it, or a ^block's own name.</summary>
    internal override Guid? Place(Guid note, string name)
    {
        var key = name.StartsWith('^') ? name : string.Join(' ', LeftOutOfLinks().Replace(name, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return new Guid(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(note.ToString("N") + "#" + key.ToLowerInvariant())).AsSpan(0, 16));
    }

    [GeneratedRegex(@"[#|^:%\[\]\\`*_=~]")]
    private static partial Regex LeftOutOfLinks();

    private readonly Dictionary<string, ImportPage> _folderPages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The page a folder becomes: the note of its own name, in it or beside it, or an empty
    /// one. A folder at the vault's top is a group, not a page.</summary>
    private ImportPage? FolderPage(string folder)
    {
        if (!folder.Contains('/')) return null;
        if (_folderPages.TryGetValue(folder, out var page)) return page;
        var name = folder[(folder.LastIndexOf('/') + 1)..];
        page = _notesByPath.GetValueOrDefault(folder + "/" + name) ?? _notesByPath.GetValueOrDefault(folder)
            ?? new ImportPage { Key = folder + "/", Title = name, FileHash = string.Empty, IsFolder = true, Group = folder.Split('/')[0], Parent = FolderPage(FolderOf(folder)) };
        return _folderPages[folder] = page;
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
        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        var all = SafeFiles(root).ToLookup(path => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
        List<string> texts = [.. all[true]];
        var notes = new VaultNote[texts.Count];
        NoteImport.SideBySide(texts.Count, cancellation, i =>
        {
            var path = texts[i];
            var relative = Relative(path);
            var bytes = File.ReadAllBytes(path);
            var text = NoteFileService.ReadTextWithFallback(bytes);
            var info = new FileInfo(path);
            notes[i] = new VaultNote
            {
                Key = relative, Title = Path.GetFileNameWithoutExtension(relative), RelativePath = relative, FullPath = path, Text = text,
                // Until pages could hold pages, each folder was a group of its own.
                FormerGroup = relative.Count(c => c == '/') > 1 ? string.Join(" / ", FolderOf(relative).Split('/')) : null,
                FileHash = System.Convert.ToHexString(SHA256.HashData(bytes)),
                CreatedUtc = info.CreationTimeUtc, ModifiedUtc = info.LastWriteTimeUtc,
                Properties = MarkdownFrontMatter.Split(text).Properties
            };
        });
        Array.Sort(notes, (a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        return new ObsidianVault(root, !StrictLineBreaks(root), notes, all[false].Select(Relative));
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
        if (_notesByName.TryGetValue(NameOf(path), out var named) && named.Where(n => EndsWith(WithoutExtension(n.RelativePath), path)).ToList() is { Count: > 0 } matches)
            return Nearest(matches, n => n.Folder, n => n.RelativePath, from);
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
        else if (_filesByName.TryGetValue(NameOf(path), out var named) && named.Where(f => EndsWith(f, path)).ToList() is { Count: > 0 } matches) found = Nearest(matches, FolderOf, f => f, from);
        return found is null ? null : Path.Combine(Root, found.Replace('/', Path.DirectorySeparatorChar));
    }

    private static T Nearest<T>(List<T> candidates, Func<T, string> folder, Func<T, string> path, VaultNote from)
        => candidates.OrderBy(c => string.Equals(folder(c), from.Folder, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(c => path(c).Length).ThenBy(c => path(c), StringComparer.OrdinalIgnoreCase).First();

    /// <summary>Whether a link names the file at this path, by all of it or its end.</summary>
    private static bool EndsWith(string path, string link)
        => path.EndsWith(link, StringComparison.OrdinalIgnoreCase) && (path.Length == link.Length || path[^(link.Length + 1)] == '/');

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string FolderOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty;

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
