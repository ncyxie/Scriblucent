using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public sealed class NoteSearchIndexTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Scriblucent-search-tests", Guid.NewGuid().ToString("N"))).FullName;
    private string Texts => Path.Combine(_directory, NoteTextStore.TextFolderName);
    private string IndexPath => Path.Combine(_directory, NoteSearchIndex.FileName);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string Modern(params string[] paragraphs) => ScribDoc.Serialize(ScribDoc.Doc([.. paragraphs.Select(text => (JsonNode)new JsonObject
        { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) })]));

    private (string File, string? Folder, string? Format) Text(string content, string? format = ScribDoc.Format)
        => (NoteTextStore.Put(Texts, content), Texts, format);

    private static HashSet<string> Found(NoteSearchIndex index, string word) => index.Find([word]).GetAwaiter().GetResult()[word];

    [Fact]
    public void It_finds_words_anywhere_in_a_text_as_search_compares_them()
    {
        var index = new NoteSearchIndex(IndexPath);
        var lithuanian = Text(Modern("Šiandien graži diena", "Antra pastraipa"));
        var english = Text(Modern("The quick brown fox"));
        var quoted = Text(Modern("A \"quoted\" word"));
        var plain = Text("plain old text", null);
        Assert.True(index.Add([lithuanian, english, quoted, plain]).GetAwaiter().GetResult());
        Assert.Equal([lithuanian.File], Found(index, "ŠIANDIEN"));
        Assert.Equal([lithuanian.File], Found(index, "graži"));
        Assert.Equal([english.File], Found(index, "uick bro"));
        Assert.Equal([english.File], Found(index, "Fox"));
        Assert.Equal([quoted.File], Found(index, "\"quoted\""));
        Assert.Equal([plain.File], Found(index, "OLD"));
        // Shorter than the index's runs of three letters: looked for in every text.
        Assert.Equal(new[] { lithuanian.File, english.File }.Order(), Found(index, "ie").Union(Found(index, "he")).Order());
        Assert.Empty(Found(index, "dienaAntra")); // paragraphs never run together
        Assert.Empty(Found(index, "missing"));
    }

    [Fact]
    public void A_text_is_indexed_once_and_forgotten_when_no_note_names_it()
    {
        var index = new NoteSearchIndex(IndexPath);
        var kept = Text(Modern("Kept words")); var gone = Text(Modern("Gone words"));
        Assert.True(index.Add([kept, gone]).GetAwaiter().GetResult());
        Assert.False(index.Add([kept, gone]).GetAwaiter().GetResult());
        index.Forget(new HashSet<string> { kept.File }).GetAwaiter().GetResult();
        Assert.Equal([kept.File], Found(index, "words"));
        // A new start reads which texts the index has from the index itself.
        var again = new NoteSearchIndex(IndexPath);
        Assert.False(again.Add([kept]).GetAwaiter().GetResult());
        Assert.True(again.Add([gone]).GetAwaiter().GetResult());
    }

    [Fact]
    public void A_damaged_index_is_made_anew_and_a_lost_text_is_left_out()
    {
        File.WriteAllText(IndexPath, "not a database");
        var index = new NoteSearchIndex(IndexPath);
        var text = Text(Modern("Recovered words"));
        Assert.True(index.Add([text, ("0000000000000000000000000000000000000000.gz", Texts, ScribDoc.Format)]).GetAwaiter().GetResult());
        Assert.Equal([text.File], Found(index, "recovered"));
    }
}
