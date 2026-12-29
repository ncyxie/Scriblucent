using System.Windows;
using System.Windows.Controls;

namespace Scriblucent.Controls;

/// <summary>A short list inside a card that long lists use again for another item: its rows go on to the next
/// item's list too. An ItemsControl alone makes them anew each time, the dearest part of scrolling to a question.</summary>
public sealed class KeptItemsControl : ItemsControl
{
    private readonly Stack<DependencyObject> _kept = [];
    private object? _shown;

    protected override DependencyObject GetContainerForItemOverride() => _kept.TryPop(out var row) ? row : base.GetContainerForItemOverride();

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        base.ClearContainerForItemOverride(element, item);
        // Another list has come. A row taken out of the same one may still be on its way out of sight.
        if (!ReferenceEquals(ItemsSource, _shown)) _kept.Push(element);
    }

    protected override void OnItemsSourceChanged(System.Collections.IEnumerable oldValue, System.Collections.IEnumerable newValue)
    {
        base.OnItemsSourceChanged(oldValue, newValue);
        _shown = newValue;
    }
}
