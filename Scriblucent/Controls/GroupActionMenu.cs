using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Localization;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent.Controls;

/// <summary>
/// What can be done to a group of pages, from the notes dashboard's group header or the pages
/// tree's: the same colours, the same dialogs, the same steps (each undoable).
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
    internal static ContextMenu Build(MainViewModel vm, Guid groupId, Window? owner)
    {
        var menu = new ContextMenu();
        var color = new MenuItem { Header = LocalizationService.GetString("GroupBackgroundColor") };
        foreach (var (key, hex) in Colors)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) => Later(() => { if (Find(vm, groupId) is { } group) vm.SetGroupBackgroundColor(group, hex); });
            color.Items.Add(item);
        }
        menu.Items.Add(color);
        menu.Items.Add(new Separator());
        var rename = new MenuItem { Header = LocalizationService.GetString("RenameGroup") };
        rename.Click += (_, _) => Later(() => { if (Find(vm, groupId) is { } group) Rename(vm, group, owner); });
        menu.Items.Add(rename);
        var disband = new MenuItem { Header = LocalizationService.GetString("DisbandGroup") };
        disband.Click += (_, _) => Later(() => { if (Find(vm, groupId) is { } group) Disband(vm, group, owner); });
        menu.Items.Add(disband);
        return menu;
    }

    internal static void Rename(MainViewModel vm, NoteGroupViewModel group, Window? owner)
    {
        var dialog = new SimpleInputDialog(LocalizationService.GetString("RenameGroup"), LocalizationService.GetString("RenameGroupPrompt"), group.Name);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        if (dialog.ShowDialog() == true) vm.RenameGroup(group, dialog.InputText);
    }

    /// <summary>Delete the group's pages with it, or keep them ungrouped (asked).</summary>
    internal static void Disband(MainViewModel vm, NoteGroupViewModel group, Window? owner)
    {
        var result = ModernDialog.Show(owner, LocalizationService.GetString("DisbandGroup"), LocalizationService.GetString("DisbandGroupPrompt"),
            ModernDialogTone.Warning, LocalizationService.GetString("DeleteGroupNotes"), LocalizationService.GetString("Cancel"),
            LocalizationService.GetString("KeepNotesUngrouped"), primaryStyle: ModernDialogButtonStyle.Danger, secondaryStyle: ModernDialogButtonStyle.Warning);
        if (result is ModernDialogResult.Cancel or ModernDialogResult.None) return;
        vm.DisbandGroup(group, deleteNotes: result == ModernDialogResult.Primary);
    }

    private static NoteGroupViewModel? Find(MainViewModel vm, Guid id) => vm.NoteGroups.FirstOrDefault(g => g.GroupId == id);

    // After the menu has closed and given the keyboard back.
    private static void Later(Action action) => Application.Current.Dispatcher.BeginInvoke(action, DispatcherPriority.Input);
}
