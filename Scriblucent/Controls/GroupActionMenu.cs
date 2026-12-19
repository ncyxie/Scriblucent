using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent.Controls;

/// <summary>
/// What can be done to a group, from its dashboard's header or the side panel's: the same colours,
/// the same dialogs, the same steps (each undoable), whichever kind it groups.
/// </summary>
internal static class GroupActionMenu
{
    /// <summary>The colours a group can take, as the dashboard's palette offers them.</summary>
    internal static readonly (string Key, string Color)[] Colors =
    [
        ("GroupColorDefault", "#F8FAFF"), ("GroupColorBlue", "#EEF0FE"), ("GroupColorMint", "#ECFDF3"),
        ("GroupColorRose", "#FFF1F2"), ("GroupColorAmber", "#FFFBEB"), ("GroupColorLilac", "#F5F3FF"),
        ("GroupColorTeal", "#F0FDFA"), ("GroupColorSlate", "#F8FAFC"), ("GroupColorPeach", "#FFF7ED"),
    ];

    /// <summary>The tree's menu for a group: its colour, then rename and disband, as the dashboard
    /// offers them.</summary>
    internal static ContextMenu Build(MainViewModel vm, EditorDocumentKind kind, Guid groupId, Window? owner)
    {
        // Found again when chosen: the dashboard may have made its groups anew meanwhile.
        object? Find() => vm.GroupOf(kind, groupId);
        var menu = new ContextMenu();
        var color = new MenuItem { Header = LocalizationService.GetString("GroupBackgroundColor") };
        AddColors(color, hex => Later(() => { if (Find() is { } group) vm.ColorGroup(group, hex); }));
        menu.Items.Add(color);
        menu.Items.Add(new Separator());
        AddActions(menu, vm, Find, owner, line: false);
        return menu;
    }

    // ---- The two buttons of a group's header on a dashboard: each has a menu, filled as it opens ---------

    internal static void OpenColors(object button) { FillColors(button); Open(button); }
    internal static void OpenActions(object button) { FillActions(button); Open(button); }

    internal static void FillColors(object button)
    {
        if (button is not FrameworkElement { ContextMenu: { } menu } element) return;
        menu.Items.Clear();
        // At once: the palette marks the group's colour right after.
        AddColors(menu, hex => { if (element.DataContext is { } group && Window.GetWindow(element)?.DataContext is MainViewModel vm) vm.ColorGroup(group, hex); });
    }

    internal static void FillActions(object button)
    {
        if (button is not FrameworkElement { ContextMenu: { } menu } element || Window.GetWindow(element) is not { DataContext: MainViewModel vm } owner) return;
        menu.Items.Clear();
        AddActions(menu, vm, () => element.DataContext, owner, line: true);
    }

    private static void Open(object button)
    {
        if (button is FrameworkElement { ContextMenu: { } menu } element) UiMotion.OpenContextMenu(menu, element);
    }

    private static void AddColors(ItemsControl menu, Action<string> choose)
    {
        foreach (var (key, hex) in Colors)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), Tag = hex };
            item.Click += (_, _) => choose(hex);
            menu.Items.Add(item);
        }
    }

    private static void AddActions(ContextMenu menu, MainViewModel vm, Func<object?> find, Window? owner, bool line)
    {
        void Add(string key, Action<object> run)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) => Later(() => { if (find() is { } group) run(group); });
            menu.Items.Add(item);
        }
        Add("RenameGroup", group => Rename(vm, group, owner));
        if (line) menu.Items.Add(new Separator());
        Add("DisbandGroup", group => Disband(vm, group, owner));
    }

    internal static void Rename(MainViewModel vm, object group, Window? owner)
    {
        var dialog = new SimpleInputDialog(LocalizationService.GetString("RenameGroup"), LocalizationService.GetString("RenameGroupPrompt"), MainViewModel.GroupName(group));
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        if (dialog.ShowDialog() == true) vm.NameGroup(group, dialog.InputText);
    }

    /// <summary>Delete what the group holds with it, or keep it ungrouped (asked).</summary>
    internal static void Disband(MainViewModel vm, object group, Window? owner)
    {
        var notes = group is NoteGroupViewModel;
        var result = ModernDialog.Show(owner, LocalizationService.GetString("DisbandGroup"), LocalizationService.GetString("DisbandGroupPrompt"),
            ModernDialogTone.Warning, LocalizationService.GetString(notes ? "DeleteGroupNotes" : "DeleteGroupItems"), LocalizationService.GetString("Cancel"),
            LocalizationService.GetString(notes ? "KeepNotesUngrouped" : "KeepItemsUngrouped"), primaryStyle: ModernDialogButtonStyle.Danger, secondaryStyle: ModernDialogButtonStyle.Warning);
        if (result is ModernDialogResult.Cancel or ModernDialogResult.None) return;
        vm.DisbandAnyGroup(group, deleteItems: result == ModernDialogResult.Primary);
    }

    // After the menu has closed and given the keyboard back.
    private static void Later(Action action) => Application.Current.Dispatcher.BeginInvoke(action, DispatcherPriority.Input);
}
