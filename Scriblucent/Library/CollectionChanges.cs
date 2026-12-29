using System.Collections.ObjectModel;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>Changes to long lists a screen is bound to, without a walk of the list per item.</summary>
internal static class CollectionChanges
{
    /// <summary>From how many on a list is told of all at once rather than of each.</summary>
    private const int Many = 128;

    internal static void AddMany<T>(this BulkObservableCollection<T> collection, IReadOnlyCollection<T> items) where T : class
    {
        if (items.Count >= Many) collection.AddRange(items);
        else foreach (var item in items) collection.Add(item);
    }

    internal static void RemoveMany<T>(this ObservableCollection<T> collection, IReadOnlyCollection<T> items) where T : class
    {
        if (items.Count == 0) return;
        var leaving = new HashSet<T>(items);
        if (items.Count >= Many && collection is BulkObservableCollection<T> bulk)
        {
            var remaining = collection.Where(item => !leaving.Contains(item)).ToList();
            if (remaining.Count != collection.Count) bulk.ReplaceAll(remaining);
            return;
        }
        for (var i = collection.Count - 1; i >= 0; i--)
            if (leaving.Contains(collection[i])) collection.RemoveAt(i);
    }

    /// <summary>The same items as <paramref name="desired"/>, in its order, moving only what must move.</summary>
    internal static void ArrangeAs<T>(this ObservableCollection<T> collection, IReadOnlyList<T> desired)
        where T : class
    {
        if (Math.Abs(collection.Count - desired.Count) >= Many && collection is BulkObservableCollection<T> bulk) { bulk.ReplaceAll(desired); return; }

        // Hash-backed lookups instead of List/ObservableCollection .Contains()/.IndexOf() -
        // those are O(n) linear scans, which turned every pass below into O(n^2) for large groups.
        var desiredSet = new HashSet<T>(desired);
        for (var i = collection.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(collection[i]))
                collection.RemoveAt(i);
        }

        var existingSet = new HashSet<T>(collection);
        foreach (var item in desired)
        {
            if (existingSet.Add(item))
                collection.Add(item);
        }

        var indexOf = new Dictionary<T, int>(collection.Count);
        for (var i = 0; i < collection.Count; i++)
            indexOf[collection[i]] = i;

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            var currentIndex = indexOf[item];
            if (currentIndex == i)
                continue;

            collection.Move(currentIndex, i);

            // Move shifts every index strictly between the old and new position by one;
            // keep the lookup in sync so later iterations still resolve the right index.
            if (currentIndex > i)
            {
                for (var j = currentIndex; j > i; j--)
                    indexOf[collection[j]] = j;
            }
            else
            {
                for (var j = currentIndex; j < i; j++)
                    indexOf[collection[j]] = j;
            }

            indexOf[item] = i;
        }
    }
}
