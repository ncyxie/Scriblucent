using Scriblucent.Services;

namespace Scriblucent.Tests;

public sealed class MindMapOutputParserTests
{
    [Fact]
    public void ParseOutlineText_PlainIndentedTextBuildsTree()
    {
        var nodes = MindMapOutputParser.ParseOutlineText("""
        Main topic
          First branch
            Child point
        Second branch
        """);

        Assert.Equal(2, nodes.Count);
        Assert.Equal("Main topic", nodes[0].Text);
        Assert.Equal("First branch", nodes[0].Children[0].Text);
        Assert.Equal("Second branch", nodes[1].Text);
    }

    [Fact]
    public void What_follows_a_heading_stands_under_it()
    {
        static string Shape(IEnumerable<Models.MindMapNode> nodes) => string.Join(", ", nodes.Select(n => n.Text + (n.Children.Count > 0 ? $"({Shape(n.Children)})" : "")));
        Assert.Equal("Heart(Chambers(Left(Thick wall), Right), Valves(Four of them)), Lungs(Air)", Shape(MindMapOutputParser.ParseOutlineText("""
        # Heart
        ## **Chambers**
        - Left:
          - Thick wall
        - Right

        ## Valves
        Four of them
        ---
        # Lungs
        1. Air
        """)));
    }

    [Theory]
    [InlineData("- apples", "apples")]
    [InlineData("-apples", "apples")]
    [InlineData("2) pears", "pears")]
    [InlineData("**Aorta**: the largest", "Aorta: the largest")]
    [InlineData("1.5 million people", "1.5 million people")]
    [InlineData("- 1.5 million people", "1.5 million people")]
    [InlineData("-5 °C at night", "-5 °C at night")]
    [InlineData("---", "")]
    public void A_list_mark_goes_and_a_number_stays(string line, string text) => Assert.Equal(text, MindMapOutputParser.NormalizeNodeText(line));
}
