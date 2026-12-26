using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>What just went to the trash, with Undo. It goes at once when Undo would no longer bring back
/// just that.</summary>
public sealed class TrashedNotice : UndoNotice
{
    private MainViewModel? _vm;
    private TrashedStep? _step;

    public TrashedNotice()
    {
        DataContextChanged += (_, _) => Follow();
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => Follow();
    }

    private void Follow()
    {
        var vm = IsLoaded ? DataContext as MainViewModel : null;
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null) _vm.MovedToTrash -= Tell;
        Hide();
        _vm = vm;
        if (_vm is not null) _vm.MovedToTrash += Tell;
    }

    private void Tell(TrashedStep step)
    {
        if (_step is not null) _step.History.Changed -= CheckStep;
        _step = step;
        step.History.Changed += CheckStep;
        Show(LocalizationService.GetString("MovedToTrash"), step.What, () => { if (step.CanUndo) step.History.Undo(); });
    }

    private void CheckStep() { if (_step is { CanUndo: false }) Hide(); }

    protected override void OnHidden()
    {
        if (_step is not null) _step.History.Changed -= CheckStep;
        _step = null;
    }
}
