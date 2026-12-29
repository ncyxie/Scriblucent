using System.Globalization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>The page menu both views build: one list, one order, one set of names.</summary>
public class PageActionCatalogTests
{
    private static PageAction[][] Groups(EditorDocumentKind kind, bool grouped, bool onDashboard)
        => PageActionCatalog.Menu(kind, grouped, onDashboard).Select(group => group.ToArray()).ToArray();

    [Theory]
    [InlineData(EditorDocumentKind.Note)] [InlineData(EditorDocumentKind.Flashcards)] [InlineData(EditorDocumentKind.MindMap)] [InlineData(EditorDocumentKind.Quiz)]
    public void Every_kind_offers_the_same_in_the_same_order_and_pages_add_only_their_own(EditorDocumentKind kind)
    {
        PageAction[] pagesOnly = [PageAction.NewSubpage, PageAction.CopyLink, PageAction.Icon, PageAction.Export, PageAction.ReplaceFromFile];
        foreach (var grouped in new[] { false, true })
            foreach (var onDashboard in new[] { false, true })
            {
                PageAction[][] shared =
                [
                    [PageAction.Open, PageAction.OpenInNewTab],
                    grouped ? [PageAction.Favorite, PageAction.Rename, PageAction.MoveTo, PageAction.RemoveFromGroup, PageAction.Duplicate]
                        : [PageAction.Favorite, PageAction.Rename, PageAction.MoveTo, PageAction.Duplicate],
                    [PageAction.Info, PageAction.Schedule],
                    [PageAction.Select],
                    [PageAction.Delete],
                ];
                var offered = Groups(kind, grouped, onDashboard);
                Assert.Equal(shared, offered.Select(group => group.Except(pagesOnly).ToArray()));
                // The dashboard adds only Replace from file.
                var own = offered.SelectMany(group => group).Intersect(pagesOnly).Order();
                Assert.Equal(kind == EditorDocumentKind.Note ? pagesOnly.Where(action => onDashboard || action != PageAction.ReplaceFromFile).Order() : [], own);
            }
        Assert.Equal([PageAction.Favorite, PageAction.CopyLink, PageAction.Icon, PageAction.Rename, PageAction.MoveTo, PageAction.RemoveFromGroup, PageAction.Duplicate],
            Groups(EditorDocumentKind.Note, grouped: true, onDashboard: false)[1]);
    }

    [Fact]
    public void Only_a_top_level_page_in_a_group_counts_as_grouped()
    {
        var group = Guid.NewGuid();
        var root = new NoteDocument { GroupId = group };
        Assert.True(PageActionCatalog.CanLeaveGroup(root));
        // Subpages carry their root's group, but leave it only with their root.
        Assert.False(PageActionCatalog.CanLeaveGroup(new NoteDocument { GroupId = group, ParentNoteId = root.Id }));
        Assert.False(PageActionCatalog.CanLeaveGroup(new NoteDocument()));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("lt")]
    public void Every_item_has_its_words_and_favourites_are_never_pins(string culture)
    {
        var resources = new System.Resources.ResourceManager("Scriblucent.Resources.Strings", typeof(PageActionCatalog).Assembly);
        var language = CultureInfo.GetCultureInfo(culture);
        foreach (var action in Enum.GetValues<PageAction>())
            foreach (var favorite in new[] { false, true })
            {
                var key = PageActionCatalog.HeaderKey(action, favorite);
                Assert.False(string.IsNullOrWhiteSpace(resources.GetString(key, language)), $"{key} has no {culture} text");
            }
        Assert.Equal(resources.GetString("AddToFavorites", language), resources.GetString(PageActionCatalog.HeaderKey(PageAction.Favorite, favorite: false), language));
        Assert.Equal(resources.GetString("RemoveFromFavorites", language), resources.GetString(PageActionCatalog.HeaderKey(PageAction.Favorite, favorite: true), language));
    }

    [Fact]
    public void A_page_link_names_its_page_and_a_block_link_its_page_too()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"scriblucent-note://{id}", PageActionCatalog.PageLink(id));
        Assert.Equal(id, PageActionCatalog.LinkedPage(PageActionCatalog.PageLink(id)));
        Assert.Equal(id, PageActionCatalog.LinkedPage($"  scriblucent-note://{id}#block-7 \r\n"));
        Assert.Null(PageActionCatalog.LinkedPage("https://example.com"));
        Assert.Null(PageActionCatalog.LinkedPage($"see scriblucent-note://{id}"));
        Assert.Null(PageActionCatalog.LinkedPage(null));
    }
}
