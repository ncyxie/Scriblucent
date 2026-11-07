using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;

namespace Scriblucent.Views;

public partial class InsertTableDialog : Window
{
    private readonly OverlayDialogAnimator _animator;
    private bool _closing;
    private bool _initialized;
    private Popup? _help;
    public int Rows { get; private set; }
    public int Columns { get; private set; }

    public InsertTableDialog(int rows, int columns)
    {
        InitializeComponent();
        _animator = ((OverlayDialogShell)Content).BindAnimator(this);
        Services.WindowThemeService.Register(this);
        RowsBox.Text = rows.ToString(CultureInfo.InvariantCulture);
        ColumnsBox.Text = columns.ToString(CultureInfo.InvariantCulture);
        _initialized = true;
        ValidateSize();
        Loaded += (_, _) => { OverlayDialogBoundsHelper.Apply(this); UiMotion.ConfigurePopupsForWindow(this); _animator.BeginOpen(() => { RowsBox.Focus(); RowsBox.SelectAll(); }); };
        Closed += (_, _) => { if (_help is not null) _help.IsOpen = false; };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayDialogBoundsHelper.Apply(this);
    }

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
        ValidationText.Show(valid ? null : LocalizationService.GetString("TableSizeInvalid"));
    }
    private void Ok_Click(object sender, RoutedEventArgs e) { if (ConfirmButton.IsEnabled) Finish(true); }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Finish(false);
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (_help is { IsOpen: true }) { _help.IsOpen = false; return; }
        var hint = new TextBlock { Text = LocalizationService.GetString("TableSizeLimits"), Width = 250, TextWrapping = TextWrapping.Wrap };
        hint.SetResourceReference(StyleProperty, "FormHelperTextStyle");
        var face = new SurfaceMaterialBorder { CornerRadius = (CornerRadius)FindResource("Radius.Control"), Padding = new Thickness(10), BorderThickness = new Thickness(1), Child = hint };
        face.SetResourceReference(Border.BackgroundProperty, "CardBackground");
        face.SetResourceReference(Border.BorderBrushProperty, "PopupBorder");
        SurfaceMaterial.SetKind(face, SurfaceMaterialKind.Raised);
        var root = new Grid { Margin = new Thickness(12) };
        root.Children.Add(new BakedElevationLayer { Kind = BakedElevationLayer.ElevationKind.Button });
        root.Children.Add(face);
        _help = new Popup { Child = root, AllowsTransparency = true, StaysOpen = false, Placement = PlacementMode.Top, PlacementTarget = HelpButton };
        UiMotion.AttachPopupOpenAnimation(_help);
        _help.IsOpen = true;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_help is { IsOpen: true }) { _help.IsOpen = false; HelpButton.Focus(); }
        else Finish(false);
    }
    private void Finish(bool accepted)
    {
        if (_closing) return;
        _closing = true;
        if (_help is not null) _help.IsOpen = false;
        _animator.BeginClose(() => { DialogResult = accepted; Close(); });
    }
}
