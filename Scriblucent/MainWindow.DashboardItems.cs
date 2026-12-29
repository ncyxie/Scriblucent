using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

/// <summary>What a card does on every dashboard, as a row does in the pages tree: a click opens it,
/// Ctrl or the middle button opens it behind, and the keys act on the card last pressed or reached.</summary>
public partial class MainWindow
{
    /// <summary>Ctrl held: open in a tab behind the one in front.</summary>
    internal static bool OpensBehind => Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

    internal void OpenDashboardItem(object? item, bool background = false) => EditorWorkspace.OpenItem(item, background);

    /// <summary>Any document there is, found by its name or by what is in it (Ctrl+K), and opened.</summary>
    internal void GoToDocument(Window owner)
    {
        if (DataContext is MainViewModel vm && PageSearchDialog.ChooseDocument(vm, owner, out var behind) is { } item) OpenDashboardItem(item, behind);
    }

    // ---- Middle button -------------------------------------------------------------------------

    private object? _middlePress;

    /// <summary>The item whose card (or recent button) this is part of; null away from them.</summary>
    private static object? DashboardItemAt(DependencyObject? source, out CollectionSelectionFrame? frame)
    {
        for (frame = null; source is not null; source = EditorSelectionInput.Parent(source))
        {
            if (source is CollectionSelectionFrame card && card.DataContext is ILibraryItem) { frame = card; return card.DataContext; }
            if (source is Button { Tag: { } tag } && tag is ILibraryItem) return tag;
        }
        return null;
    }

    // On a card the press is the card's; away from them it goes on to scroll the list.
    private void DashboardItem_MiddleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        _middlePress = DashboardItemAt(e.OriginalSource as DependencyObject, out var frame);
        if (_middlePress is null) return;
        frame?.TakePointerFocus();
        e.Handled = true;
    }

    private void DashboardItem_MiddleUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _middlePress is not { } pressed) return;
        _middlePress = null; e.Handled = true;
        if (ReferenceEquals(DashboardItemAt(e.OriginalSource as DependencyObject, out _), pressed)) OpenDashboardItem(pressed, background: true);
    }

    // ---- Keyboard ------------------------------------------------------------------------------

    private bool IsDashboardCovered => new UIElement[] { SettingsPanelControl, AboutPanelControl, NoteSchedulePanelControl, TrashPanelControl }
        .Any(panel => panel.Visibility == Visibility.Visible);

    private static bool InTextField(KeyEventArgs e)
    {
        for (var p = e.OriginalSource as DependencyObject; p is not null; p = EditorSelectionInput.Parent(p))
            if (p is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox) return true;
        return false;
    }

    /// <summary>The tree's keys, on the card with the keyboard (its own buttons and fields keep theirs).</summary>
    private void DashboardItemKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.A && modifiers == ModifierKeys.Control)
        {
            if (InTextField(e)) return;
            vm.DashboardSelection.SelectAll(); e.Handled = true; return;
        }
        // One history with the side panel's list of the same kind: another kind's would change out of sight.
        if (e.Key is Key.Z or Key.Y && modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (InTextField(e)) return;
            if (e.Key == Key.Y || modifiers.HasFlag(ModifierKeys.Shift)) vm.ActiveLibrary.Redo(); else vm.ActiveLibrary.Undo();
            e.Handled = true; return;
        }
        if (e.OriginalSource is not CollectionSelectionFrame { DataContext: ILibraryItem item }) return;
        switch (e.Key)
        {
            case Key.Enter when modifiers is ModifierKeys.None or ModifierKeys.Control: OpenDashboardItem(item, background: modifiers == ModifierKeys.Control); break;
            case Key.F2 when modifiers == ModifierKeys.None: ItemActionMenu.Rename(vm.LibraryOf(item.Kind), [item.Document.Id], this); break;
            case Key.Delete when modifiers == ModifierKeys.None && !vm.DashboardSelection.IsActive: vm.LibraryOf(item.Kind).RequestDelete(item); break;
            default: return;
        }
        e.Handled = true;
    }
}
