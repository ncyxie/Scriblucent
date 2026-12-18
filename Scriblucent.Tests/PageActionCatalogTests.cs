using System.Globalization;
using Scriblucent.Models;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

/// <summary>The page menu both views build: one list, one order, one set of names.</summary>
public class PageActionCatalogTests
{
    private static PageAction[][] Groups(bool grouped, bool onDashboard)
        => PageActionCatalog.Menu(grouped, onDashboard).Select(group => group.ToArray()).ToArray();

    [Fact]
    public void Both_views_offer_the_same_actions_in_the_same_order()
    {
        PageAction[][] tree =
        [
            [PageAction.Open, PageAction.OpenInNewTab, PageAction.NewSubpage],
            [PageAction.Favorite, PageAction.CopyLink, PageAction.Icon, PageAction.Rename, PageAction.MoveTo, PageAction.Duplicate],
            [PageAction.Export, PageAction.Info, PageAction.Schedule],
            [PageAction.Select],
            [PageAction.Delete],
        ];
        Assert.Equal(tree, Groups(grouped: false, onDashboard: false));
        // The dashboard adds only Replace from file, at the end of its group.
        var dashboard = Groups(grouped: false, onDashboard: true);
        Assert.Equal(tree.SelectMany(g => g).Append(PageAction.ReplaceFromFile).Order(), dashboard.SelectMany(g => g).Order());
        Assert.Equal([PageAction.Export, PageAction.Info, PageAction.Schedule, PageAction.ReplaceFromFile], dashboard[2]);
    }

    [Fact]
    public void A_grouped_page_can_leave_its_group_from_either_view()
    {
        foreach (var onDashboard in new[] { false, true })
        {
            var edit = Groups(grouped: true, onDashboard)[1];
            Assert.Equal([PageAction.Favorite, PageAction.CopyLink, PageAction.Icon, PageAction.Rename, PageAction.MoveTo, PageAction.RemoveFromGroup, PageAction.Duplicate], edit);
        }
    }

    [Fact]
    public void Only_a_top_level_page_in_a_group_counts_as_grouped()
    {
        var group = Guid.NewGuid();
        var root = new NoteDocument { GroupId = group };
        Assert.True(PageActionCatalog.IsGroupedPage(root));
        // Subpages carry their root's group, but leave it only with their root.
        Assert.False(PageActionCatalog.IsGroupedPage(new NoteDocument { GroupId = group, ParentNoteId = root.Id }));
        Assert.False(PageActionCatalog.IsGroupedPage(new NoteDocument()));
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
