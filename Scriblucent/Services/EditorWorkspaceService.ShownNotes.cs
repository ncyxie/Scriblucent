using System.Text.Json.Nodes;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

public sealed partial class EditorWorkspaceService : IShownNotes
{
    ShownNote? IShownNotes.Find(Guid id)
    {
        if (StoredNote(id) is not { } note) return null;
        // One that is open is shown as it is being written.
        if (OpenNote(id) is { } open && open.LastReported is { } now) return new(open.WorkspaceTitle, now, () => ScribDoc.Parse(now.Content), Anywhere: true);
        return new(note.Title, (note.LastModified, note.Text), () => NoteContentReader.Read(note).Document, note.ContentFormat == ScribDoc.Format);
    }

    Guid? IShownNotes.Choose(System.Windows.Window owner, Guid? except) => Views.PageSearchDialog.ChooseNote(ViewModel, owner, except, "EmbedChooseTitle");

    IDisposable IShownNotes.Follow(Action changed) => new Following(ViewModel.Notes, changed);

    private sealed class Following : IDisposable
    {
        private readonly ViewModels.ITreeSource _notes;
        private readonly Action _changed;
        internal Following(ViewModels.ITreeSource notes, Action changed) { (_notes, _changed) = (notes, changed); _notes.PageTreeChanged += Tell; }
        private void Tell(object? sender, ViewModels.PageTreeChangedEventArgs e) => _changed();
        public void Dispose() => _notes.PageTreeChanged -= Tell;
    }

    void IShownNotes.Open(Guid id, JsonObject part)
    {
        _openNote(id);
        if (ScribDocEmbeds.IsWhole(part) || OpenNote(id) is not { } open || ((IShownNotes)this).Find(id)?.Read() is not { } doc || ScribDocEmbeds.Begin(doc, part) is not { } first) return;
        var place = ScribDocEmbeds.Headings(doc).FindIndex(heading => heading.Node == first);
        if (place >= 0) open.NavigateToHeading(place);
        else if (Guid.TryParse(ScribDoc.Text(part["block"]), out var block)) open.NavigateToBlock(block);
    }
}
