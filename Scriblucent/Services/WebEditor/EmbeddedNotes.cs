using System.Text.Json.Nodes;
using Scriblucent.Controls;

namespace Scriblucent.Services.WebEditor;

/// <param name="Title">As it is now, also while it is being changed.</param>
/// <param name="Stamp">Another one when its text is another.</param>
/// <param name="Read">Its text; null when it cannot be read.</param>
/// <param name="Anywhere">Whether it can be read away from the window's thread.</param>
internal sealed record ShownNote(string Title, object Stamp, Func<JsonObject?> Read, bool Anywhere);

/// <summary>Where shown notes come from: the library, and the notes that are open.</summary>
internal interface IShownNotes
{
    ShownNote? Find(Guid id);
    /// <summary>Asks for a note, one left out; null when none was chosen.</summary>
    Guid? Choose(System.Windows.Window owner, Guid? except);
    /// <summary>Told when a note was renamed, deleted or brought back, until disposed.</summary>
    IDisposable Follow(Action changed);
    /// <summary>Opens a note at a part of it.</summary>
    void Open(Guid id, JsonObject part);
}

/// <summary>Brings a page the notes it shows inside its own, and again each time one of them changed.</summary>
internal sealed class EmbeddedNotes : IDisposable
{
    /// <summary>About as much text as eight pages: a longer note shows its beginning here, and is opened for the rest.</summary>
    private const int Limit = 80_000;

    internal static IShownNotes? Source { get; set; }
    private static event Action<Guid>? Changed;
    /// <summary>A note's text is another now.</summary>
    internal static void Tell(Guid note) => Changed?.Invoke(note);

    private readonly WebEditorSurface _surface;
    private readonly Func<Guid> _own;
    private readonly bool _all;
    private List<Wanted> _wanted = [];
    private IDisposable? _following;
    private bool _reading, _again, _disposed;

    private sealed class Wanted(JsonObject part) { internal readonly JsonObject Part = part; internal Guid Note; internal string? Have; internal object? Stamp; }

    /// <param name="own">The note on the page: it cannot show all of itself.</param>
    /// <param name="all">Long ones too, to their end: for printing.</param>
    internal EmbeddedNotes(WebEditorSurface surface, Func<Guid> own, bool all = false)
    {
        (_surface, _own, _all) = (surface, own, all);
        _surface.MessageReceived += Receive;
        Changed += OnChanged;
    }

    private void Receive(JsonObject message)
    {
        if (ScribDoc.Text(message["type"]) == PageMessage.Embeds && message["wanted"] is JsonArray wanted)
        {
            _wanted = wanted.OfType<JsonObject>().Select(part => new Wanted(part) { Note = Guid.TryParse(ScribDoc.Text(part["note"]), out var id) ? id : default, Have = ScribDoc.Text(part["have"]) }).ToList();
            if (_wanted.Count > 0) _following ??= Source?.Follow(Refresh);
            Refresh();
        }
        else if (ScribDoc.Text(message["type"]) == PageMessage.NoteAction && ScribDoc.Text(message["action"]) == "openNote" && Guid.TryParse(ScribDoc.Text(message["note"]), out var note))
            Source?.Open(note, message);
    }

    private void OnChanged(Guid note)
    {
        if (_wanted.Any(one => one.Note == note)) Refresh();
    }

    /// <summary>Sends what is another than the page has.</summary>
    internal async void Refresh()
    {
        if (_wanted.Count == 0 || Source is not { } source) return;
        _again = true;
        if (_reading) return;
        _reading = true;
        try
        {
            while (_again && !_disposed)
            {
                _again = false;
                var changed = new JsonArray();
                foreach (var same in _wanted.GroupBy(one => one.Note).ToList())
                {
                    var note = source.Find(same.Key);
                    var stamp = note is null ? "missing" : (object)(note.Title, note.Stamp);
                    var parts = same.Where(one => !stamp.Equals(one.Stamp)).ToList();
                    if (parts.Count == 0) continue;
                    var own = same.Key == _own(); var limit = _all ? int.MaxValue : Limit;
                    var texts = parts.Select(one => (JsonObject)one.Part.DeepClone()).ToList();
                    List<JsonObject> Read()
                    {
                        var doc = note?.Read();
                        return texts.Select(part => Shown(note?.Title, doc, part, own, limit)).ToList();
                    }
                    var shown = note?.Anywhere == true ? await Task.Run(Read) : Read();
                    if (_disposed) return;
                    foreach (var (one, now) in parts.Zip(shown))
                    {
                        one.Stamp = stamp;
                        if (ScribDoc.Text(now["have"]) == one.Have) continue;
                        one.Have = ScribDoc.Text(now["have"]);
                        changed.Add((JsonNode)now);
                    }
                }
                if (changed.Count > 0) _surface.Post(new JsonObject { ["type"] = HostMessage.Embeds, ["notes"] = changed });
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { CrashLog.Append("EmbeddedNotes", error); }
        finally { _reading = false; }
    }

    /// <summary>What the page is told about one shown note.</summary>
    /// <param name="title">Null when the note is not there.</param>
    internal static JsonObject Shown(string? title, JsonObject? doc, JsonObject part, bool own, int limit)
    {
        var shown = new JsonObject { ["key"] = ScribDoc.Text(part["key"]) };
        if (title is not null) shown["title"] = title;
        string? why = title is null ? "missing" : doc is null ? "unreadable" : null;
        if (doc is not null)
        {
            shown["headings"] = ScribDocEmbeds.Parts(doc);
            if (own && ScribDocEmbeds.IsWhole(part)) why = "self";
            else if (ScribDocEmbeds.Take(doc, part, limit, out var rest) is not { } content) why = "part";
            else if (content.OfType<JsonObject>().All(block => ScribDoc.Text(block["type"]) == "paragraph" && block["content"] is not JsonArray { Count: > 0 })) why = "empty";
            else (shown["content"], shown["rest"]) = (content, rest);
        }
        if (why is not null) shown["why"] = why;
        shown["have"] = NoteContentReader.Hash(shown.ToJsonString());
        return shown;
    }

    /// <summary>A note with those it shows written into it, for a file other programs read.</summary>
    internal static JsonObject Filled(JsonObject doc)
        => Source is { } source ? ScribDocEmbeds.Filled(doc, id => source.Find(id) is { } note ? (note.Title, note.Read()) : null) : doc;

    public void Dispose()
    {
        _disposed = true;
        _surface.MessageReceived -= Receive;
        Changed -= OnChanged;
        _following?.Dispose();
    }
}
