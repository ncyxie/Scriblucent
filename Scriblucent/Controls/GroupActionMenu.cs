using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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
        foreach (var (key, hex) in Colors)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) => Later(() => { if (Find() is { } group) vm.ColorGroup(group, hex); });
            color.Items.Add(item);
        }
        menu.Items.Add(color);
        menu.Items.Add(new Separator());
        var rename = new MenuItem { Header = LocalizationService.GetString("RenameGroup") };
        rename.Click += (_, _) => Later(() => { if (Find() is { } group) Rename(vm, group, owner); });
        menu.Items.Add(rename);
        var disband = new MenuItem { Header = LocalizationService.GetString("DisbandGroup") };
        disband.Click += (_, _) => Later(() => { if (Find() is { } group) Disband(vm, group, owner); });
        menu.Items.Add(disband);
        return menu;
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
