using System.Collections.ObjectModel;
using System.Windows.Media;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>A group of notes, flashcard sets, quizzes or mind maps, as its dashboard shows it.</summary>
public sealed class LibraryGroupViewModel : ViewModelBase
{
    private string _name;
    private Brush _backgroundBrush;
    private Brush _foregroundBrush;

    public LibraryGroupViewModel(EditorDocumentKind kind, Guid groupId, string name, string backgroundColor, IEnumerable<ILibraryItem> items, GroupDisclosureState? disclosure = null)
    {
        Kind = kind;
        GroupId = groupId;
        Disclosure = disclosure ?? new GroupDisclosureState();
        _name = name;
        BackgroundColor = backgroundColor;
        _backgroundBrush = GroupBrushFactory.Create(backgroundColor);
        _foregroundBrush = GroupBrushFactory.CreateForeground(backgroundColor);
        Items = new BulkObservableCollection<ILibraryItem>(items);
    }

    public EditorDocumentKind Kind { get; }
    public Guid GroupId { get; }
    public GroupDisclosureState Disclosure { get; }
    public ObservableCollection<ILibraryItem> Items { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string BackgroundColor { get; private set; }

    public Brush BackgroundBrush
    {
        get => _backgroundBrush;
        private set => SetProperty(ref _backgroundBrush, value);
    }

    public Brush ForegroundBrush
    {
        get => _foregroundBrush;
        private set => SetProperty(ref _foregroundBrush, value);
    }

    public void SetBackground(string backgroundColor)
    {
        BackgroundColor = backgroundColor;
        BackgroundBrush = GroupBrushFactory.Create(backgroundColor);
        ForegroundBrush = GroupBrushFactory.CreateForeground(backgroundColor);
    }
}
