using System.Windows;
using Scriblucent.Controls;

namespace Scriblucent.Views;

public partial class ItemInfoDialog : DialogWindow
{
    public IReadOnlyList<InfoRow> PrimaryRows { get; }
    public IReadOnlyList<InfoRow> AdvancedRows { get; }

    public ItemInfoDialog(string title, IEnumerable<(string Label, string Value)> primaryRows, IEnumerable<(string Label, string Value)> advancedRows)
    {
        PrimaryRows = primaryRows.Select(row => new InfoRow(row.Label, row.Value)).ToList();
        AdvancedRows = advancedRows.Select(row => new InfoRow(row.Label, row.Value)).ToList();
        InitializeComponent();
        Title = title;
        DataContext = this;
    }

    public sealed record InfoRow(string Label, string Value);

    private void Close_Click(object sender, RoutedEventArgs e) => Leave(true);
}
