using System.Windows;
using Scriblucent.Services;

namespace Scriblucent.Tests;

public class NoteTableDataTests
{
    [Theory]
    [InlineData("\"one\ttwo\"\tthree\r\nfour\t\"five\nsix\"", "one\ttwo", "five\nsix")]
    [InlineData("\"a\"\"b\"\tthree\nfour\tfive\n", "a\"b", "five")]
    public void Quoted_grid_clipboard_preserves_tabs_newlines_and_quotes(string text, string first, string last)
    {
        Assert.True(NoteTableData.TryParseGrid(text, out var grid));
        Assert.Equal(2, grid.Length); Assert.Equal(first, grid[0][0]); Assert.Equal(last, grid[1][1]);
    }

    [Theory]
    [InlineData("a\tb\nc")]
    [InlineData("\"unclosed\tb")]
    [InlineData("plain text")]
    public void Invalid_or_plain_text_is_not_silently_treated_as_a_grid(string text)
        => Assert.False(NoteTableData.TryParseGrid(text, out _));

    [Fact]
    public void Private_grid_format_supports_a_single_column_without_reclassifying_plain_text()
    {
        var data = new DataObject(); data.SetData(NoteTableData.ClipboardGridFormat, "one\ntwo");
        Assert.True(NoteTableData.TryReadGrid(data, out var grid));
        Assert.Equal(2, grid.Length); Assert.Single(grid[0]);
    }
}
