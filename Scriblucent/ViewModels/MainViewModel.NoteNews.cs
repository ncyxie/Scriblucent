using System.Windows.Threading;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.ViewModels;

/// <summary>Which cards, quizzes and maps have a note that says something else now. Only the dashboard in front
/// is looked at, only sets whose note was saved since, and away from the window's thread.</summary>
public sealed partial class MainViewModel
{
    /// <summary>What was compared, not to be compared again.</summary>
    private readonly Dictionary<Guid, (NoteSeen Seen, DateTime At)> _noteNews = [];
    private bool _noteNewsQueued;
    private int _noteNewsRound;

    private void QueueNoteNews()
    {
        if (_noteNewsQueued || _activeKind == EditorDocumentKind.Note) return;
        _noteNewsQueued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () => { _noteNewsQueued = false; await CheckNoteNewsAsync(); }, DispatcherPriority.ApplicationIdle);
    }

    internal async Task CheckNoteNewsAsync()
    {
        var round = ++_noteNewsRound;
        if (_activeKind == EditorDocumentKind.Note || ActiveLibrary is not { IsReady: true } library || !Notes.IsReady) return;
        var on = AiFeatureGate.IsEnabled;
        // With nothing in it yet there is nothing to keep up; a map always has its middle.
        var none = _activeKind == EditorDocumentKind.MindMap ? 1 : 0;
        var linked = library.Items.Where(item => on && item.Count > none && item.Document.NoteSeen is { } seen && seen.Note == item.Document.SourceNoteId).ToList();
        foreach (var item in library.Items.Except(linked)) item.HasNoteNews = false;
        if (linked.Count == 0) return;
        var wanted = linked.Select(item => item.Document.NoteSeen!.Note).ToHashSet();
        var notes = Notes.Items.Where(note => wanted.Contains(note.Document.Id)).Select(note => note.Document).DistinctBy(note => note.Id).ToDictionary(note => note.Id);
        var read = new Dictionary<Guid, StudyNote?>();
        foreach (var item in linked)
        {
            var seen = item.Document.NoteSeen!;
            if (!notes.TryGetValue(seen.Note, out var note) || note.LastModified == seen.At) { item.HasNoteNews = false; continue; }
            var at = note.LastModified;
            if (_noteNews.TryGetValue(item.Document.Id, out var known) && known == (seen, at)) { item.HasNoteNews = true; continue; }
            if (!read.TryGetValue(note.Id, out var says))
                read[note.Id] = says = await NoteContentReader.MarkdownAsync(note) is { } text ? await Task.Run(() => StudyNote.Read(text)) : null;
            var changed = says is not null && await Task.Run(() => NoteRecord.Changed(seen.Text, says).Count > 0);
            if (round != _noteNewsRound) return;
            if (changed) _noteNews[item.Document.Id] = (seen, at);
            // Kept with the library's next change: by itself it is not worth writing it for.
            else if (item.Document.NoteSeen == seen) item.Document.NoteSeen = seen with { At = at };
            item.HasNoteNews = changed;
        }
    }
}
