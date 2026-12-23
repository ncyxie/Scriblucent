using System.Text;
using System.Windows;
using System.Windows.Documents;

namespace Scriblucent.Services;

internal static class NoteTableData
{
    internal const double DefaultColumnWidth = 160;
    internal const string ClipboardGridFormat = "Scriblucent.TableGrid";

    internal static TableRow[] Rows(Table table)
        => table.RowGroups.Cast<TableRowGroup>().SelectMany(group => group.Rows.Cast<TableRow>()).ToArray();

    internal static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
    {
        for (var current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
            if (current is T found) return found;
        return null;
    }

    internal static bool TryReadGrid(IDataObject data, out string[][] grid)
    {
        var ownGrid = EditorPaste.Read(data, ClipboardGridFormat) as string;
        var text = ownGrid ?? EditorPaste.Read(data, DataFormats.UnicodeText) as string ?? EditorPaste.Read(data, DataFormats.Text) as string;
        var tableSource = ownGrid is not null
            || EditorPaste.Read(data, DataFormats.Rtf) is string rtf && rtf.Contains("\\trowd", StringComparison.Ordinal)
            || EditorPaste.Read(data, DataFormats.Html) is string html && html.Contains("<table", StringComparison.OrdinalIgnoreCase);
        return TryParseGrid(text, out grid, tableSource);
    }

    internal static bool TryParseGrid(string? text, out string[][] grid, bool allowSingleColumn = false)
    {
        grid = [];
        if (text is null || text.Length == 0 && !allowSingleColumn) return false;
        var rows = new System.Collections.Generic.List<string[]>();
        var fields = new System.Collections.Generic.List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var closedQuote = false;
        var hasSeparator = false;
        var atRowEnd = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch != '"') field.Append(ch);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else { quoted = false; closedQuote = true; }
                atRowEnd = false;
                continue;
            }
            if (ch == '"' && field.Length == 0 && !closedQuote) { quoted = true; atRowEnd = false; continue; }
            if (ch is '\t' or '\r' or '\n')
            {
                fields.Add(field.ToString()); field.Clear(); closedQuote = false;
                if (ch == '\t') { hasSeparator = true; atRowEnd = false; }
                else
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    rows.Add(fields.ToArray()); fields.Clear(); atRowEnd = true;
                }
            }
            else
            {
                if (closedQuote) return false;
                field.Append(ch); atRowEnd = false;
            }
        }
        if (quoted) return false;
        if (!atRowEnd) { fields.Add(field.ToString()); rows.Add(fields.ToArray()); }
        if ((!hasSeparator && !allowSingleColumn) || rows.Count == 0 || (rows[0].Length < 2 && !allowSingleColumn)
            || rows.Any(row => row.Length != rows[0].Length)) return false;
        grid = rows.ToArray();
        return true;
    }
}
