using System.Text.Json.Nodes;

namespace Scriblucent.Services.WebEditor;

/// <summary>Logical table geometry shared by validation and native rendering, including spans.</summary>
internal static class ScribDocTables
{
    internal sealed record Cell(JsonObject Node, int Row, int Column, int RowSpan, int ColumnSpan);
    internal sealed record Grid(int Rows, int Columns, List<Cell> Cells, double[] Widths);

    internal static bool TryRead(JsonObject table, out Grid grid)
    {
        grid = new(0, 0, [], []);
        if (table["content"] is not JsonArray { Count: > 0 and <= 10000 } rows) return false;
        if (table["attrs"]?["cellSpacing"] is { } spacing && (ScribDoc.Number(spacing) is not { } s || s < 0 || s > 1000)) return false;
        var occupied = new Dictionary<(int Row, int Column), Cell>();
        var cells = new List<Cell>();
        var columns = 0;
        for (var r = 0; r < rows.Count; r++)
        {
            // A row whose places all belong to cells joined from above has none of its own.
            if (rows[r] is not JsonObject line || line["content"] is not (null or JsonArray)) return false;
            var c = 0;
            foreach (var node in line["content"] as JsonArray ?? [])
            {
                if (node is not JsonObject cell) return false;
                while (occupied.ContainsKey((r, c))) c++;
                var attrs = cell["attrs"] as JsonObject;
                foreach (var name in new[] { "shading", "borderColor" })
                    if (attrs?[name] is { } color && (ScribDoc.Text(color) is not { } text || ScribDocFlowBuilder.TryColor(text) is null)) return false;
                foreach (var name in new[] { "rowspan", "colspan" })
                    if (attrs?.ContainsKey(name) == true && ScribDoc.Number(attrs[name]) is null) return false;
                foreach (var name in new[] { "padding", "borderWidths" })
                    if (attrs?[name] is { } inset && (inset is not JsonArray { Count: 4 } values
                        || values.Any(v => ScribDoc.Number(v) is not { } n || n < 0))) return false;
                var rs = ScribDoc.Number(attrs?["rowspan"]) ?? 1;
                var cs = ScribDoc.Number(attrs?["colspan"]) ?? 1;
                if (rs < 1 || cs < 1 || rs != Math.Truncate(rs) || cs != Math.Truncate(cs)
                    || rs > rows.Count - r || cs > 10000 - c || (long)rows.Count * (c + cs) > 1_000_000) return false;
                var item = new Cell(cell, r, c, (int)rs, (int)cs);
                for (var y = r; y < r + rs; y++)
                    for (var x = c; x < c + cs; x++)
                        if (!occupied.TryAdd((y, x), item)) return false;
                cells.Add(item);
                c += (int)cs;
                columns = Math.Max(columns, c);
            }
        }
        if (columns == 0 || occupied.Count != rows.Count * columns) return false;
        var widths = Enumerable.Repeat(double.NaN, columns).ToArray();
        foreach (var cell in cells)
        {
            if (cell.Node["attrs"]?["colwidth"] is not { } value) continue;
            if (value is not JsonArray array || array.Count != cell.ColumnSpan) return false;
            for (var i = 0; i < array.Count; i++)
            {
                if (ScribDoc.Number(array[i]) is not { } width || width <= 0) return false;
                var column = cell.Column + i;
                if (!double.IsNaN(widths[column]) && Math.Abs(widths[column] - width) > .01) return false;
                widths[column] = width;
            }
        }
        for (var i = 0; i < widths.Length; i++) if (double.IsNaN(widths[i])) widths[i] = NoteTableData.DefaultColumnWidth;
        grid = new(rows.Count, columns, cells, widths);
        return true;
    }
}
