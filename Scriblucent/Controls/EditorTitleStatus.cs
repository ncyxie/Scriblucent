using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

internal enum EditorSaveFeedback { None, Saving, Saved, Failed }

/// <summary>Beside a document's title: whether it is saved. A document saves itself, so this is quiet:
/// "Saved" stays until the next change, and a save that was asked for answers with a short light. One that failed
/// stays until a save succeeds. The glyph and label share one rendered surface and one presence clock.</summary>
public sealed class EditorTitleStatus : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(EditorTitleStatus), new PropertyMetadata(string.Empty));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private static readonly Geometry Check = FrozenGeometry("M 1,7 L 5,11 L 13,3");
    private static readonly Geometry Cross = FrozenGeometry("M 3,3 L 11,11 M 11,3 L 3,11");
    private bool _everSaved;
    private readonly Grid _glyphSlot = new() { Width = 20, MinHeight = 26, Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed };
    internal readonly System.Windows.Shapes.Path Glyph = new()
    {
        Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, StrokeThickness = 1.5,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
    };
    private readonly System.Windows.Shapes.Ellipse _wash = new()
    {
        Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0
    };
    internal readonly TextBlock Label = new() { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
    internal EditorSaveFeedback Feedback { get; private set; }

    public EditorTitleStatus()
    {
        IsHitTestVisible = false;
        Focusable = false;
        _wash.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SavedFeedbackWash");
        Label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Text)) { Source = this });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _glyphSlot.Children.Add(_wash);
        _glyphSlot.Children.Add(Glyph);
        row.Children.Add(_glyphSlot);
        row.Children.Add(Label);
        Content = row;
    }

    /// <summary>Something changed: it is no longer saved.</summary>
    internal void Edited()
    {
        if (Feedback != EditorSaveFeedback.Failed) Clear();
    }

    /// <summary>A save succeeded, but something changed since.</summary>
    internal void SavedBefore()
    {
        _everSaved = true;
        Clear();
    }

    private void Clear()
    {
        if (Feedback == EditorSaveFeedback.None) return;
        Feedback = EditorSaveFeedback.None;
        UiMotion.SetInlineStatusVisible(this, false, animate: IsLoaded);
    }

    /// <summary>What looked like a change left nothing to save.</summary>
    internal void Unchanged() { if (_everSaved && Feedback == EditorSaveFeedback.None) ShowSaved(false); }

    /// <summary>A write that takes long enough to be wondered about.</summary>
    internal void ShowSaving() { if (Feedback != EditorSaveFeedback.Failed) Show(EditorSaveFeedback.Saving, "Saving"); }
    internal void ShowSaved(bool asked)
    {
        _everSaved = true;
        Show(EditorSaveFeedback.Saved, "Saved", asked);
    }
    internal void ShowFailure() => Show(EditorSaveFeedback.Failed, "NotSaved");

    private void Show(EditorSaveFeedback feedback, string text, bool lit = false)
    {
        Feedback = feedback;
        Text = LocalizationService.GetString(text);
        _glyphSlot.Visibility = feedback == EditorSaveFeedback.Saving ? Visibility.Collapsed : Visibility.Visible;
        UiMotion.Stop(_wash);
        _wash.Opacity = lit && MotionPolicy.ExpressiveExtras ? 1 : 0;
        if (_wash.Opacity > 0) UiMotion.Fade(_wash, 0, 1400, UiMotion.InOutSine);
        Glyph.Data = feedback == EditorSaveFeedback.Saved ? Check : Cross;
        Glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
            feedback == EditorSaveFeedback.Failed ? "AccentDanger" : "AccentSuccess");
        UiMotion.SetInlineStatusVisible(this, true, animate: IsLoaded);
    }

    private static Geometry FrozenGeometry(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
