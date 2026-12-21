using System.Text.Json;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;
public class NoteHierarchyTests
{
    [Fact] public void Old_notes_are_roots_and_parent_roundtrips()
    {
        var old = JsonSerializer.Deserialize<NoteDocument>("{\"Title\":\"Old\"}")!; Assert.Null(old.ParentNoteId);
        old.ParentNoteId = Guid.NewGuid(); Assert.Equal(old.ParentNoteId,JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.Serialize(old))!.ParentNoteId);
    }
    [Fact] public void Repairs_cycles_orphans_and_active_children_of_trashed_parents_without_losing_pages()
    {
        var a = new NoteDocument(); var b = new NoteDocument { ParentNoteId = a.Id }; a.ParentNoteId = b.Id;
        var orphan = new NoteDocument { ParentNoteId = Guid.NewGuid(),Content = "Keep" };
        var deleted = new NoteDocument { IsDeleted = true }; var active = new NoteDocument { ParentNoteId = deleted.Id };
        NoteDocument[] pages = [a,b,orphan,deleted,active]; Assert.True(NoteHierarchy.Repair(pages)); Assert.False(NoteHierarchy.Repair(pages));
        Assert.Null(orphan.ParentNoteId); Assert.Equal("Keep",orphan.Content); Assert.Null(active.ParentNoteId);
        Assert.Equal(5,new NoteHierarchy(pages).Notes.Count);
    }
    [Fact] public void Rejects_self_descendant_missing_and_deleted_parent()
    {
        var root = new NoteDocument(); var child = new NoteDocument { ParentNoteId = root.Id }; var deleted = new NoteDocument { IsDeleted = true };
        var tree = new NoteHierarchy([root,child,deleted]);
        Assert.False(tree.CanMove(root.Id,root.Id)); Assert.False(tree.CanMove(root.Id,child.Id)); Assert.False(tree.CanMove(root.Id,Guid.NewGuid()));
        Assert.False(tree.CanMove(child.Id,deleted.Id)); Assert.True(tree.CanMove(child.Id,null));
    }
    [Fact] public void Traverses_twenty_thousand_pages_iteratively()
    {
        var pages = new List<NoteDocument>(); Guid? parent = null;
        for (int i=0;i<20_000;i++) { var note = new NoteDocument { ParentNoteId = parent }; pages.Add(note); parent = note.Id; }
        Assert.False(NoteHierarchy.Repair(pages)); var index = new NoteHierarchy(pages);
        Assert.Equal(20_000,index.Branch(pages[0].Id).Count); Assert.Equal(19_999,index.Ancestors(pages[^1].Id).Count);
    }
    [Fact] public void Branch_copy_leads_links_to_the_copies_and_keeps_blocks_and_external_links()
    {
        var parent = new NoteDocument { ContentFormat = ScribDoc.Format }; var child = new NoteDocument { ParentNoteId = parent.Id,ContentFormat = ScribDoc.Format };
        var block = Guid.NewGuid().ToString(); var external = Guid.NewGuid();
        parent.Content = "{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"Child\",\"marks\":[{\"type\":\"link\",\"attrs\":{\"href\":\"scriblucent-note://"+child.Id+"#"+block+"\"}}]}]}]}";
        child.Content = "{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\",\"attrs\":{\"blockId\":\""+block+"\"},\"content\":[{\"type\":\"text\",\"text\":\"External\",\"marks\":[{\"type\":\"link\",\"attrs\":{\"href\":\"scriblucent-note://"+external+"\"}}]}]}]}";
        var copies = NoteBranchCopy.Copy([parent,child]);
        Assert.Equal(copies[0].Id,copies[1].ParentNoteId); Assert.Contains($"scriblucent-note://{copies[1].Id}#{block}",copies[0].Content);
        Assert.Contains(block,copies[1].Content); Assert.Contains($"scriblucent-note://{external}",copies[1].Content); Assert.Contains(child.Id.ToString(),parent.Content);
    }
    [Fact] public void A_copy_without_page_links_shares_its_text_and_preview()
    {
        var note = new NoteDocument { ContentFormat = ScribDoc.Format, Content = "{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\",\"attrs\":{\"blockId\":\""+Guid.NewGuid()+"\"}}]}",
            CardPreview = new NotePreviewSnapshot { Text = "Preview" }, SourceContentHash = "hash" };
        var copy = NoteBranchCopy.Copy([note]).Single();
        Assert.NotEqual(note.Id,copy.Id); Assert.Same(note.Content,copy.Content); Assert.Same(note.CardPreview,copy.CardPreview); Assert.Equal("hash",copy.SourceContentHash);
    }
    [Fact] public void Import_never_attaches_a_single_page_to_an_existing_parent()
    {
        var child = new NoteDocument { ParentNoteId = Guid.NewGuid(),GroupId = Guid.NewGuid() };
        var imported = NoteBranchCopy.Copy([child],true).Single(); Assert.Null(imported.ParentNoteId); Assert.Null(imported.GroupId);
    }
    [Fact] public void Parent_change_changes_store_signature()
    {
        var note = new NoteDocument(); var before = MainViewModel.ComputeNotesStoreSignature([note],[],0,[]);
        note.ParentNoteId = Guid.NewGuid(); Assert.NotEqual(before,MainViewModel.ComputeNotesStoreSignature([note],[],0,[]));
    }
    [Fact] public async Task Archive_roundtrip_preserves_hierarchy_order_and_unicode_titles()
    {
        var folder = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString()); Directory.CreateDirectory(folder);
        try
        {
            var parent = new NoteDocument { Title = "Šaknis" }; var child = new NoteDocument { Title = "Šaknis",ParentNoteId = parent.Id };
            var path = Path.Combine(folder,"pages.zip"); await NoteBranchArchive.ExportAsync([parent,child],path,folder,CancellationToken.None);
            var read = NoteBranchArchive.Read(path,CancellationToken.None); Assert.Equal(new[]{parent.Id,child.Id},read.Select(n => n.Id));
            var imported = NoteBranchCopy.Copy(read,true); Assert.Equal(imported[0].Id,imported[1].ParentNoteId);
        }
        finally { Directory.Delete(folder,true); }
    }
    [Fact] public void Corrupt_content_is_copied_as_it_is_and_never_partly()
    {
        var note = new NoteDocument { ContentFormat = ScribDoc.Format,Content = "broken" };
        Assert.Equal("broken",NoteBranchCopy.Copy([new NoteDocument(),note])[1].Content);
        // Links to the copies cannot be found in it: the whole copy is refused, and nothing changes.
        note.Content = "broken scriblucent-note://" + note.Id;
        Assert.Throws<InvalidDataException>(() => NoteBranchCopy.Copy([new NoteDocument(),note])); Assert.Equal("broken scriblucent-note://" + note.Id,note.Content);
    }
}
