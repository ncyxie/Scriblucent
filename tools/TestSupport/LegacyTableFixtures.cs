using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DocumentList = System.Windows.Documents.List;

namespace Scriblucent.Services;

internal static class LegacyTableFixtures
{
    internal const double DefaultColumnWidth = 160;

    internal static Table Create(int rows, int columns, Brush? border = null)
    {
        var table = new Table();
        for (var column = 0; column < columns; column++)
            table.Columns.Add(new TableColumn { Width = new GridLength(DefaultColumnWidth) });
        var group = new TableRowGroup();
        for (var row = 0; row < rows; row++)
        {
            var item = new TableRow();
            for (var column = 0; column < columns; column++) item.Cells.Add(CreateCell(border));
            group.Rows.Add(item);
        }
        table.RowGroups.Add(group);
        return table;
    }

    internal static TableCell CreateCell(Brush? border = null, string text = "")
        => new(new Paragraph(new Run(text)))
        {
            BorderBrush = border ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 4, 6, 4)
        };

    internal static TableRow[] Rows(Table table)
        => table.RowGroups.Cast<TableRowGroup>().SelectMany(group => group.Rows.Cast<TableRow>()).ToArray();

    internal static bool HasHeader(Table table)
        => Rows(table).FirstOrDefault() is { Background: not null } row && row.FontWeight == FontWeights.Bold;

    internal static void ToggleHeader(Table table)
    {
        var row = Rows(table).FirstOrDefault();
        if (row is null) return;
        if (HasHeader(table)) { row.ClearValue(TextElement.FontWeightProperty); row.ClearValue(TextElement.BackgroundProperty); }
        else
        {
            row.FontWeight = FontWeights.Bold;
            // A translucent tint remains legible with the note's foreground in either theme.
            row.Background = new SolidColorBrush(Color.FromArgb(32, 96, 128, 192));
        }
    }

    internal static IEnumerable<Table> Enumerate(BlockCollection blocks)
    {
        foreach (Block block in blocks)
        {
            if (block is Table table)
            {
                yield return table;
                foreach (var cell in Rows(table).SelectMany(row => row.Cells.Cast<TableCell>()))
                    foreach (var nested in Enumerate(cell.Blocks))
                        yield return nested;
            }
            else if (block is Section section)
            {
                foreach (var nested in Enumerate(section.Blocks)) yield return nested;
            }
            else if (block is List list)
            {
                foreach (ListItem item in list.ListItems)
                    foreach (var nested in Enumerate(item.Blocks)) yield return nested;
            }
        }
    }

    internal static IEnumerable<Table> EnumerateCells(Table table)
        => Rows(table).SelectMany(row => row.Cells.Cast<TableCell>()).SelectMany(cell => Enumerate(cell.Blocks));
}
