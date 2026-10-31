using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using DocumentList = System.Windows.Documents.List;

namespace Scriblucent.Services;

// Read-only compatibility with stored WPF documents; no interactive editing machinery.
internal static class LegacyDocument
{
    internal const string ExtentPadTag = "Scriblucent.FloatingImageExtentPad";
    internal const string EditorEndPadTag = "Scriblucent.EditorEndPad";
    internal const string UncheckedPrefix = "☐ ";
    internal const string CheckedPrefix = "☑ ";
    internal sealed record MetadataEntry(int Ordinal, Guid Id, Guid? ContinuesFromId, bool ExplicitStyle, bool Checklist = false, Guid? TypographyGroup = null);
    internal sealed record Metadata(int Version, MetadataEntry[] Lists);

    internal static IEnumerable<DocumentList> Lists(BlockCollection blocks)
    {
        foreach (Block block in blocks)
        {
            if (block is DocumentList list)
            {
                yield return list;
                foreach (ListItem item in list.ListItems)
                    foreach (var child in Lists(item.Blocks)) yield return child;
            }
            else if (block is Section section)
            {
                foreach (var child in Lists(section.Blocks)) yield return child;
            }
            else if (block is Table table)
            {
                foreach (TableRowGroup group in table.RowGroups)
                foreach (TableRow row in group.Rows)
                foreach (TableCell cell in row.Cells)
                    foreach (var child in Lists(cell.Blocks)) yield return child;
            }
        }
    }

    internal static bool Checkbox(Paragraph paragraph, out TextPointer textStart, out bool isChecked)
    {
        // TextRange.Text synthesizes a marker and tab for its ancestor list. Read real characters.
        isChecked = false;
        textStart = paragraph.ContentStart;
        var pointer = paragraph.ContentStart;
        var prefix = new StringBuilder(2);
        while (prefix.Length < 2 && pointer.CompareTo(paragraph.ContentEnd) < 0)
        {
            var context = pointer.GetPointerContext(LogicalDirection.Forward);
            if (context == TextPointerContext.Text)
            {
                var run = pointer.GetTextInRun(LogicalDirection.Forward);
                int take = Math.Min(2 - prefix.Length, run.Length);
                prefix.Append(run, 0, take);
                pointer = pointer.GetPositionAtOffset(take)!;
            }
            else
            {
                // A split marker is not a prefix, even if the next line starts with
                // its missing space. Never let deletion consume another line or item.
                if (context == TextPointerContext.EmbeddedElement
                    || pointer.GetAdjacentElement(LogicalDirection.Forward) is LineBreak) return false;
                var next = pointer.GetNextContextPosition(LogicalDirection.Forward);
                if (next is null) break;
                pointer = next;
            }
        }
        var text = prefix.ToString();
        isChecked = text == CheckedPrefix;
        if (!isChecked && text != UncheckedPrefix) return false;
        textStart = pointer;
        return true;
    }

    internal static string Marker(TextMarkerStyle style, int number) => style switch
    {
        TextMarkerStyle.None => string.Empty,
        TextMarkerStyle.Disc => "• ", TextMarkerStyle.Circle => "○ ", TextMarkerStyle.Square => "■ ",
        TextMarkerStyle.LowerLatin => Letters(number).ToLowerInvariant() + ". ",
        TextMarkerStyle.UpperLatin => Letters(number) + ". ",
        TextMarkerStyle.LowerRoman => Roman(number).ToLowerInvariant() + ". ",
        TextMarkerStyle.UpperRoman => Roman(number) + ". ",
        _ => number.ToString(CultureInfo.InvariantCulture) + ". "
    };
    private static string Letters(int number)
    {
        var result = string.Empty;
        for (long value = number; value > 0; value = (value - 1) / 26)
            result = (char)('A' + (value - 1) % 26) + result;
        return result;
    }
    private static string Roman(int number)
    {
        if (number < 1 || number > 3999) return number.ToString(CultureInfo.InvariantCulture);
        var result = new StringBuilder();
        int[] values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        for (int i = 0; i < values.Length; i++) while (number >= values[i]) { result.Append(symbols[i]); number -= values[i]; }
        return result.ToString();
    }

    internal static void RemoveLegacyPads(FlowDocument document)
    {
        for (var block = document.Blocks.FirstBlock; block is not null;)
        {
            var next = block.NextBlock;
            if (Equals(block.Tag, EditorEndPadTag))
                document.Blocks.Remove(block);
            block = next;
        }
    }
}
