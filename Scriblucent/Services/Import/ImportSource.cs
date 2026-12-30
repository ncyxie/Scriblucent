using System.IO;

namespace Scriblucent.Services.Import;

/// <summary>One page of the place an import reads.</summary>
internal class ImportPage
{
    /// <summary>What names the page in its source, so importing again finds the note it became.</summary>
    public required string Key { get; init; }
    public required string Title { get; init; }
    /// <summary>Changes when the page does.</summary>
    public required string FileHash { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime ModifiedUtc { get; init; } = DateTime.UtcNow;
    /// <summary>The page this one is inside of.</summary>
    public ImportPage? Parent { get; set; }
    /// <summary>The group its branch belongs to, by name.</summary>
    public string? Group { get; set; }
    /// <summary>The group an earlier version gave it: a library that has it keeps the page there.</summary>
    public string? FormerGroup { get; init; }
    /// <summary>An empty page made for a folder, added only when a page comes into it.</summary>
    public bool IsFolder { get; init; }
}

/// <summary>A picture or another file a page names.</summary>
internal sealed record ImportFile(string Name, long Length, Func<Stream> Open);

/// <summary>A place notes come from, read and never changed.</summary>
internal abstract class ImportSource : IDisposable
{
    /// <summary>Written before every page's <see cref="ImportPage.Key"/> in the note it becomes.</summary>
    internal abstract string Origin { get; }
    internal abstract IReadOnlyList<ImportPage> Pages { get; }
    internal virtual bool NewLineBreaks => true;
    internal virtual bool IsObsidian => false;

    internal abstract ImportedText Convert(ImportPage page, IImportContext context);
    /// <summary>The page a link in another names, if any.</summary>
    internal abstract ImportPage? FindPage(string target, ImportPage from);
    /// <summary>The page a full address opens, if any.</summary>
    internal virtual ImportPage? FindAddress(string address, ImportPage from) => null;
    /// <summary>The page exists and is not imported on purpose: a link to it is only text.</summary>
    internal virtual bool IsLeftOut(ImportPage page) => false;
    internal abstract Guid? Place(Guid note, string name);
    internal abstract ImportFile? FindFile(string target, ImportPage from);

    /// <summary>Held while one of its files is read: a zip gives them one at a time, and pages are converted side by side.</summary>
    internal Lock Reading { get; } = new();

    public virtual void Dispose() { }
}
