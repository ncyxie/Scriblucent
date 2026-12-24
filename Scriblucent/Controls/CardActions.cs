using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Behaviors;

namespace Scriblucent.Controls;

/// <summary>The small buttons of a card, a row or a heading. They come when the pointer or the keyboard
/// is on it, so that what is read stays calm; "..." is always faintly there and tells
/// that there is more.</summary>
public sealed class CardActions : StackPanel
{
    private const double Faint = .45;

    /// <summary>What the pointer has to be on.</summary>
    public static readonly DependencyProperty IsHostProperty = DependencyProperty.RegisterAttached(
        "IsHost", typeof(bool), typeof(CardActions), new PropertyMetadata(false));
    public static bool GetIsHost(DependencyObject element) => (bool)element.GetValue(IsHostProperty);
    public static void SetIsHost(DependencyObject element, bool value) => element.SetValue(IsHostProperty, value);

    /// <summary>Told to what the pointer is on, whose text makes room for them.</summary>
    public static readonly DependencyProperty AreShownProperty = DependencyProperty.RegisterAttached("AreShown", typeof(bool), typeof(CardActions), new PropertyMetadata(false));
    public static bool GetAreShown(DependencyObject element) => (bool)element.GetValue(AreShownProperty);

    /// <summary>A button that tells something by itself, as the star of a favourite does, stays.</summary>
    public static readonly DependencyProperty StaysProperty = DependencyProperty.RegisterAttached("Stays", typeof(bool), typeof(CardActions),
        new PropertyMetadata(false, (d, _) => { if (VisualTreeHelper.GetParent(d) is CardActions actions) actions.Paint(actions._shown); }));
    public static bool GetStays(DependencyObject element) => (bool)element.GetValue(StaysProperty);
    public static void SetStays(DependencyObject element, bool value) => element.SetValue(StaysProperty, value);

    private static readonly DependencyProperty IsShownProperty = DependencyProperty.Register(
        "IsShown", typeof(bool), typeof(CardActions), new PropertyMetadata(false, (d, e) => ((CardActions)d).Show((bool)e.NewValue)));


    /// <summary>Where "..." stands, which stays faintly there: last, or first in a heading, so that it
    /// keeps its place while the others come beside it.</summary>
    public bool StartsWithMore { get; set; }
    public bool HasMore { get; set; } = true;

    private double _shown;
    private DependencyObject? _host;

    public CardActions()
    {
        Orientation = Orientation.Horizontal;
        Loaded += (_, _) => { if (_host is null) Bind(); };
    }

    private void Bind()
    {
        DependencyObject? host = this;
        while (host is not null && !GetIsHost(host)) host = VisualTreeHelper.GetParent(host);
        if (host is null) return;
        _host = host;
        var shown = new MultiBinding { Converter = Pointed.Instance };
        shown.Bindings.Add(new Binding(nameof(IsMouseOver)) { Source = host });
        shown.Bindings.Add(new Binding(nameof(IsKeyboardFocusWithin)) { Source = host });
        // While a list scrolls the cards pass under the pointer; none of them answers.
        shown.Bindings.Add(new Binding { Path = new PropertyPath(ScrollTileBehavior.IsScrollingProperty), Source = host });
        SetBinding(IsShownProperty, shown);
    }

    protected override void OnVisualChildrenChanged(DependencyObject added, DependencyObject removed)
    {
        base.OnVisualChildrenChanged(added, removed);
        Paint(_shown);
    }

    private void Show(bool shown)
    {
        _host?.SetValue(AreShownProperty, shown);
        var to = shown ? 1d : 0;
        if (UiMotion.IsMotionDisabled || !IsVisible) { UiMotion.Stop(UiMotion.Channel(this, MotionChannel.Presence)); Paint(to); return; }
        UiMotion.Run(this, MotionChannel.Presence,
            [UiMotion.Track(shown ? UiMotion.HoverInMs : UiMotion.HoverOutMs, UiMotion.OutCubic, _shown, to, Paint)]);
    }

    private void Paint(double shown)
    {
        _shown = shown;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var rest = GetStays(InternalChildren[i]) ? 1 : HasMore && i == (StartsWithMore ? 0 : InternalChildren.Count - 1) ? Faint : 0;
            InternalChildren[i].Opacity = rest + (1 - rest) * shown;
        }
    }

    private sealed class Pointed : IMultiValueConverter
    {
        internal static readonly Pointed Instance = new();
        // A click leaves the keyboard on the button it hit; only a key that brought it there counts.
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            => values is [bool pointer, bool keyboard, bool scrolling] && !scrolling
               && (pointer || keyboard && InputManager.Current.MostRecentInputDevice is KeyboardDevice);
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
