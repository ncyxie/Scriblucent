using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Scriblucent.Controls;

/// <summary>What looks one way to be read and another to be edited. Only the one in use is made and stands in the
/// window: a hidden one costs a long list as much as a shown one each time its card comes into view.</summary>
public sealed class ByMode : Decorator
{
    // Null while a list holds the card aside for its next item: no editor is above it then.
    private static readonly DependencyProperty IsEditingProperty = DependencyProperty.Register(
        "IsEditing", typeof(bool?), typeof(ByMode), new PropertyMetadata(null, (d, e) => ((ByMode)d).Change((bool?)e.NewValue)));

    private bool _isEditing;
    private UIElement? _viewing, _editing;

    public DataTemplate? Viewing { get; set; }
    public DataTemplate? Editing { get; set; }

    public ByMode() => SetBinding(IsEditingProperty, new Binding
    {
        Path = new PropertyPath("(0).IsEditMode", EditorChromeContext.ControllerProperty),
        RelativeSource = RelativeSource.Self,
    });

    private void Change(bool? isEditing)
    {
        if (isEditing is not { } now || now == _isEditing) return;
        _isEditing = now;
        // Laid aside it keeps its item: without one its text boxes would be emptied and filled again, and each
        // tells that to the typing service of Windows, which can take a second over a screen of them.
        if (Child is FrameworkElement aside) aside.DataContext = DataContext;
        Child = null;
    }

    // Asked only of what is shown, so what stays hidden is never made.
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null)
        {
            Child = _isEditing ? _editing ??= Make(Editing) : _viewing ??= Make(Viewing);
            Child?.ClearValue(DataContextProperty);
        }
        return base.MeasureOverride(constraint);
    }

    private static UIElement? Make(DataTemplate? template) => template?.LoadContent() as UIElement;
}
