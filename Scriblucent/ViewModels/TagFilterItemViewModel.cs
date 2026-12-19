using System.Collections.ObjectModel;

namespace Scriblucent.ViewModels;

public sealed class TagFilterItemViewModel : ViewModelBase
{
    private bool _isSelected;
    private readonly Action<string, bool> _selectionChanged;

    public TagFilterItemViewModel(string tag, bool isSelected, Action<string, bool> selectionChanged)
    {
        Tag = tag;
        _isSelected = isSelected;
        _selectionChanged = selectionChanged;
    }

    public string Tag { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SetProperty(ref _isSelected, value))
                return;

            _selectionChanged(Tag, value);
        }
    }

    /// <summary>Every tag documents have, once, in order.</summary>
    internal static List<string> Sorted(IEnumerable<List<string>?> tags) => tags.SelectMany(list => list ?? [])
        .Where(tag => !string.IsNullOrWhiteSpace(tag))
        .Select(tag => tag.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(tag => tag, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>Those tags as filters. A chosen one no document has any more is no longer chosen.</summary>
    internal static void Refresh(ObservableCollection<TagFilterItemViewModel> filters, IReadOnlyList<string> tags, HashSet<string> chosen, Action<string, bool> selectionChanged)
    {
        chosen.RemoveWhere(tag => !tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        filters.Clear();
        foreach (var tag in tags) filters.Add(new TagFilterItemViewModel(tag, chosen.Contains(tag), selectionChanged));
    }
}
