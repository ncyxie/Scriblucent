using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class NoteContentSaveTests
{
    private const string Opened = "{\"type\":\"doc\"}";

    private static NoteDocument OldNote() => new() { Content = "b2xkIHJ0Zg==", ContentFormat = null };

    [Fact]
    public void Picture_coordinate_normalization_is_not_a_content_edit_and_does_not_hide_later_undo()
    {
        var original = "old paragraph picture coordinates";
        var note = new NoteDocument { Content = original, ContentFormat = ScribDoc.Format };
        var unchanged = NoteContentSave.Resolve(note, Opened, Opened, false, false, original);
        Assert.Equal(original, unchanged.Content);
        var edited = NoteContentSave.Resolve(note, "edited", Opened, false, false, original);
        NoteContentSave.Apply(note, edited.Content, edited.Format);
        var undone = NoteContentSave.Resolve(note, Opened, Opened, false, false, original);
        Assert.Equal(Opened, undone.Content);
    }

    [Fact]
    public void An_old_note_opened_without_changes_keeps_its_stored_content()
    {
        var note = OldNote();
        var (content, format) = NoteContentSave.Resolve(note, Opened, Opened, openedOldNote: true, typographyChanged: false);
        Assert.False(NoteContentSave.Apply(note, content, format));
        Assert.Equal("b2xkIHJ0Zg==", note.Content);
        Assert.Null(note.ContentFormat);
        Assert.Empty(note.EditHistory ?? []);
    }

    [Theory]
    [InlineData("{\"type\":\"doc\",\"content\":[]}", false)]
    [InlineData(Opened, true)]
    public void Editing_an_old_note_stores_the_new_format_and_keeps_the_original(string edited, bool typographyChanged)
    {
        var note = OldNote();
        var (content, format) = NoteContentSave.Resolve(note, edited, Opened, openedOldNote: true, typographyChanged);
        Assert.True(NoteContentSave.Apply(note, content, format));
        Assert.Equal(ScribDoc.Format, note.ContentFormat);
        Assert.Equal(edited, note.Content);
        var original = Assert.Single(note.EditHistory!);
        Assert.Equal("b2xkIHJ0Zg==", original.Content);
        Assert.Null(original.Format);
        Assert.Equal(NoteContentReader.Hash("b2xkIHJ0Zg=="), note.SourceContentHash);
    }

    [Fact]
    public void A_read_only_note_has_no_editor_content_and_is_never_rewritten()
    {
        var note = OldNote();
        var (content, format) = NoteContentSave.Resolve(note, editorContent: null, Opened, openedOldNote: true, typographyChanged: true);
        Assert.False(NoteContentSave.Apply(note, content, format));
        Assert.Equal("b2xkIHJ0Zg==", note.Content);
    }

    [Fact]
    public void Pruning_the_history_never_drops_the_original_of_a_converted_note()
    {
        var note = OldNote();
        for (var i = 0; i < NoteContentSave.MaxHistoryEntries + 20; i++)
            NoteContentSave.Apply(note, $"{{\"version\":{i}}}", ScribDoc.Format);
        Assert.Equal(NoteContentSave.MaxHistoryEntries, note.EditHistory!.Count);
        Assert.Equal("b2xkIHJ0Zg==", note.EditHistory[0].Content);
        Assert.Null(note.EditHistory[0].Format);
        Assert.Equal($"{{\"version\":{NoteContentSave.MaxHistoryEntries + 18}}}", note.EditHistory[^1].Content);
    }

    [Fact]
    public void Without_an_old_original_the_oldest_versions_are_pruned()
    {
        var note = new NoteDocument { Content = "{\"version\":-1}", ContentFormat = ScribDoc.Format };
        for (var i = 0; i < NoteContentSave.MaxHistoryEntries + 5; i++)
            NoteContentSave.Apply(note, $"{{\"version\":{i}}}", ScribDoc.Format);
        Assert.Equal(NoteContentSave.MaxHistoryEntries, note.EditHistory!.Count);
        Assert.Equal("{\"version\":4}", note.EditHistory[0].Content);
    }
}
