using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;

namespace Scriblucent.Views;

public partial class InsertTableDialog : DialogWindow
{
    private bool _initialized;
    public int Rows { get; private set; }
    public int Columns { get; private set; }

    public InsertTableDialog(int rows, int columns)
    {
        InitializeComponent();
        RowsBox.Text = rows.ToString(CultureInfo.InvariantCulture);
        ColumnsBox.Text = columns.ToString(CultureInfo.InvariantCulture);
        _initialized = true;
        ValidateSize();
    }

    protected override void OnOpening() { RowsBox.Focus(); RowsBox.SelectAll(); }

    internal static bool TrySize(string rows, string columns, out int rowCount, out int columnCount)
    {
        columnCount = 0;
        return int.TryParse(rows.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out rowCount) && rowCount is >= 1 and <= 100
            && int.TryParse(columns.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out columnCount) && columnCount is >= 1 and <= 20;
    }

    private void Size_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_initialized) return;
        ValidateSize();
    }
    private void ValidateSize()
    {
        var valid = TrySize(RowsBox.Text, ColumnsBox.Text, out var rows, out var columns);
        Rows = rows; Columns = columns;
        ConfirmButton.IsEnabled = valid;
        ValidationText.Show(valid ? null : LocalizationService.GetString("TableSizeLimits"));
    }
    private void Ok_Click(object sender, RoutedEventArgs e) { if (ConfirmButton.IsEnabled) Leave(true); }
}
