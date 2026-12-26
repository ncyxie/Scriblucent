using System.Collections;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>A list AI can fill: after its items stands the place of the next one while it is still being made.</summary>
public class FilledItemsControl : ItemsControl
{
    private readonly ObservableCollection<object> _coming = [];
    // When each comes into sight, in milliseconds.
    private readonly Dictionary<object, int> _arriving = [];
    private readonly HashSet<FrameworkElement> _entering = [];

    /// <summary>How the place of the next item looks.</summary>
    public DataTemplate? ComingTemplate { get; set; }

    internal bool IsComing
    {
        get => _coming.Count > 0;
        set
        {
            if (value == IsComing) return;
            if (value) _coming.Add(new object()); else _coming.Clear();
        }
    }

    /// <summary>The foot of what stays in place above the list, drawn once something has gone under it.</summary>
    public PinnedEdge? Edge { get; set; }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (Edge is { List: null } edge && Template.FindName("PART_ScrollViewer", this) is ScrollViewer viewer) edge.List = viewer;
    }

    internal void Hold(IEnumerable items) =>
        ItemsSource = new CompositeCollection { new CollectionContainer { Collection = items }, new CollectionContainer { Collection = _coming } };

    /// <summary>What is about to be added comes into sight one after another, in the place that waited for it, and
    /// the next place after them. Only before somebody's eyes: who comes back later finds them all standing.</summary>
    internal void Arrive(IEnumerable<object> items)
    {
        if (!MotionPolicy.Enabled || !IsVisible || Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) return;
        foreach (var item in items) _arriving[item] = Math.Min(_arriving.Count, 6) * 45;
        // The place moves on, in its own container or in another.
        if (IsComing)
        {
            var delay = _arriving[_coming[0]] = Math.Min(_arriving.Count, 6) * 45 + 100;
            if (ItemContainerGenerator.ContainerFromItem(_coming[0]) is FrameworkElement next) Enter(next, delay);
        }
        // One further down has no container now; it does not come in when it is scrolled to.
        Dispatcher.BeginInvoke(_arriving.Clear, DispatcherPriority.ContextIdle);
    }

    private void Enter(FrameworkElement container, int delay)
    {
        _entering.Add(container);
        UiMotion.Stop(container);
        container.Opacity = 0;
        // Motion begins only on what is loaded, and a new container is not yet.
        if (container.IsLoaded) Dispatcher.BeginInvoke(Begin, DispatcherPriority.Loaded); else container.Loaded += OnLoaded;

        void OnLoaded(object sender, RoutedEventArgs e) { container.Loaded -= OnLoaded; Begin(); }
        void Begin()
        {
            if (!_entering.Remove(container)) return;
            var rise = UiMotion.ChannelTranslate(container, MotionChannel.Presence);
            rise.Y = MotionPolicy.Spatial ? 10 : 0;
            SurfaceMotion.Arrive(container, 240, translate: rise, startDelayMs: delay);
        }
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        if (element is FrameworkElement container && _entering.Remove(container)) container.Opacity = 1;
        base.ClearContainerForItemOverride(element, item);
    }

    // The coming one is an item like the others, in a container like theirs: lists that reuse their containers allow no second kind.
    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ContentPresenter container && _coming.Contains(item)) container.ContentTemplate = ComingTemplate;
        if (_arriving.TryGetValue(item, out var delay)) Enter((FrameworkElement)element, delay);
    }
}
