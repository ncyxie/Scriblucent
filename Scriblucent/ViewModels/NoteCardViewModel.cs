using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>A note's card: what the others show, and its preview and where it stands.</summary>
public sealed class NoteCardViewModel : LibraryItemViewModel<NoteDocument>
{
    private NotePreviewSnapshot? _preview;
    /// <summary>The preview kept with the note is shown once it is found to be of its text.</summary>
    private bool _previewNeedsValidation;

    public NoteCardViewModel(NoteDocument document) : base(document)
    {
        if (document.CardPreview is { Version: NotePreviewService.Version } preview) (_preview, _previewNeedsValidation) = (preview, true);
    }

    public override EditorDocumentKind Kind => EditorDocumentKind.Note;
    protected override string UntitledKey => "Untitled";

    // ---- Where it stands ----------------------------------------------------------------------------

    /// <summary>The titles of the pages it is under; empty for one at the top.</summary>
    public string ParentPath { get; private set; } = "";
    public int SubpageCount { get; private set; }
    public override int Count => SubpageCount;
    public string SubpageCountText => LocalizationService.Count("SubpageCountFormat", SubpageCount);

    internal void ShowPlace(string parentPath, int subpages)
    {
        if (ParentPath != parentPath)
        {
            ParentPath = parentPath;
            OnPropertyChanged(nameof(ParentPath));
        }
        if (SubpageCount == subpages) return;
        SubpageCount = subpages;
        OnPropertyChanged(nameof(SubpageCount));
        OnPropertyChanged(nameof(SubpageCountText));
    }

    // ---- What its card shows of its text --------------------------------------------------------------

    /// <summary>The preview's text. Reading a note's text takes a while: only a card on the screen asks.</summary>
    public string Content => Preview.Text;

    public NotePreviewSnapshot Preview
    {
        get
        {
            if (_preview is { } known && !_previewNeedsValidation) return known;
            var startedAt = ScrollPerfDiag.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            _preview = NotePreviewService.Build(Document);
            _previewNeedsValidation = false;
            Document.CardPreview = _preview;
            Document.SearchablePreview = null;
            if (startedAt != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds is >= 20 and var ms)
                ScrollPerfDiag.Log($"notePreviewDecode\tms={ms:F2}\timages={Document.Images?.Count ?? 0}");
            return _preview;
        }
    }

    /// <summary>True once the preview has been read, so that nothing asks for it while many are loaded.</summary>
    internal bool IsContentPreviewCached => _preview is not null && !_previewNeedsValidation;
    /// <summary>Reads it before its card needs it, so that scrolling never waits for it.</summary>
    internal void WarmContentPreview() => _ = Preview;

    protected override void NotifyContentChanged()
    {
        OnPropertyChanged(nameof(SubpageCountText));
    }

    /// <summary>Its text is another. The preview is read now, so that it is saved with the note.</summary>
    internal void NotifyTextChanged()
    {
        _preview = null;
        Document.SearchablePreview = null;
        NotifyChanged();
        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(Preview));
        WarmContentPreview();
    }
}
