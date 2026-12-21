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

    private static async Task<HashSet<string>> Found(NoteSearchIndex index, string word) => (await index.Find([word]))[word];

    [Fact]
    public async Task It_finds_words_anywhere_in_a_text_as_search_compares_them()
    {
        var index = new NoteSearchIndex(IndexPath);
        var lithuanian = Text(Modern("Šiandien graži diena", "Antra pastraipa"));
        var english = Text(Modern("The quick brown fox"));
        var quoted = Text(Modern("A \"quoted\" word"));
        var plain = Text("plain old text", null);
        Assert.True(await index.Add([lithuanian, english, quoted, plain]));
        Assert.Equal([lithuanian.File], await Found(index, "ŠIANDIEN"));
        Assert.Equal([lithuanian.File], await Found(index, "graži"));
        Assert.Equal([english.File], await Found(index, "uick bro"));
        Assert.Equal([english.File], await Found(index, "Fox"));
        Assert.Equal([quoted.File], await Found(index, "\"quoted\""));
        Assert.Equal([plain.File], await Found(index, "OLD"));
        // Shorter than the index's runs of three letters: looked for in every text.
        Assert.Equal(new[] { lithuanian.File, english.File }.Order(), (await Found(index, "ie")).Union(await Found(index, "he")).Order());
        Assert.Empty(await Found(index, "dienaAntra")); // paragraphs never run together
        Assert.Empty(await Found(index, "missing"));
    }

    [Fact]
    public async Task A_text_is_indexed_once_and_forgotten_when_no_note_names_it()
    {
        var index = new NoteSearchIndex(IndexPath);
        var kept = Text(Modern("Kept words")); var gone = Text(Modern("Gone words"));
        Assert.True(await index.Add([kept, gone]));
        Assert.False(await index.Add([kept, gone]));
        await index.Forget(new HashSet<string> { kept.File });
        Assert.Equal([kept.File], await Found(index, "words"));
        // A new start reads which texts the index has from the index itself.
        var again = new NoteSearchIndex(IndexPath);
        Assert.False(await again.Add([kept]));
        Assert.True(await again.Add([gone]));
    }

    [Fact]
    public async Task A_damaged_index_is_made_anew_and_a_lost_text_is_left_out()
    {
        File.WriteAllText(IndexPath, "not a database");
        var index = new NoteSearchIndex(IndexPath);
        var text = Text(Modern("Recovered words"));
        Assert.True(await index.Add([text, ("0000000000000000000000000000000000000000.gz", Texts, ScribDoc.Format)]));
        Assert.Equal([text.File], await Found(index, "recovered"));
    }
}
