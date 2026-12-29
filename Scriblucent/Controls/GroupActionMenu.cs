using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Behaviors;
using Scriblucent.Icons;
using Scriblucent.Library;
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
        var library = vm.LibraryOf(kind);
        LibraryGroupViewModel? Find() => library.GroupOf(groupId);
        var menu = new ContextMenu();
        var color = new MenuItem { Header = LocalizationService.GetString("GroupBackgroundColor") };
        AddColors(color, hex => Later(() => { if (Find() is { } group) library.ColorGroup(group, hex); }));
        menu.Items.Add(color);
        menu.Items.Add(new Separator());
        AddActions(menu, library, Find, owner);
        return menu;
    }

    /// <summary>The "..." of a group's heading on a dashboard.</summary>
    internal static void Open(Button button)
    {
        if (button.DataContext is not LibraryGroupViewModel group || Window.GetWindow(button) is not { DataContext: MainViewModel vm } owner) return;
        var library = vm.LibraryOf(group.Kind);
        var chosen = Colors.FirstOrDefault(entry => string.Equals(entry.Color, group.BackgroundColor, StringComparison.OrdinalIgnoreCase));
        new MoreMenu()
            .Add(AppIconKind.ArrowUp, "MoveUp", () => ItemReorderBehavior.MoveFromHandle(button, after: false), enabled: ItemReorderBehavior.CanMoveFromHandle(button, after: false))
            .Add(AppIconKind.ArrowDown, "MoveDown", () => ItemReorderBehavior.MoveFromHandle(button, after: true), enabled: ItemReorderBehavior.CanMoveFromHandle(button, after: true))
            .Line()
            .Add(AppIconKind.Edit, "RenameGroup", () => Rename(library, group, owner))
            .Sub(AppIconKind.Color, "GroupBackgroundColor", chosen.Key is { } key ? MoreMenu.Text(key) : null, menu =>
            {
                foreach (var (name, hex) in Colors) menu.Choice(MoreMenu.Text(name), hex == chosen.Color, () => library.ColorGroup(group, hex), Accent(button, hex));
            })
            .Line()
            .Add(AppIconKind.Ungroup, "DisbandGroup", () => Disband(library, group, owner))
            .Open(button);
    }

    /// <summary>The colour as a heading's bar shows it.</summary>
    private static Brush? Accent(FrameworkElement on, string hex) => new Converters.GroupAccentConverter().Convert(
        [hex, on.TryFindResource("ContentInsetSurface"), on.TryFindResource("AccentPrimary")], typeof(Brush), null!, System.Globalization.CultureInfo.InvariantCulture) as Brush;

    private static void AddColors(ItemsControl menu, Action<string> choose)
    {
        foreach (var (key, hex) in Colors)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), Tag = hex };
            item.Click += (_, _) => choose(hex);
            menu.Items.Add(item);
        }
    }

    private static void AddActions(ContextMenu menu, IDocumentLibrary library, Func<LibraryGroupViewModel?> find, Window? owner)
    {
        void Add(string key, Action<LibraryGroupViewModel> run)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) => Later(() => { if (find() is { } group) run(group); });
            menu.Items.Add(item);
        }
        Add("RenameGroup", group => Rename(library, group, owner));
        Add("DisbandGroup", group => Disband(library, group, owner));
    }

    internal static void Rename(IDocumentLibrary library, LibraryGroupViewModel group, Window? owner)
    {
        var dialog = new SimpleInputDialog(LocalizationService.GetString("RenameGroup"), LocalizationService.GetString("RenameGroupPrompt"), group.Name, LocalizationService.GetString("Rename"));
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        if (dialog.ShowDialog() == true) library.RenameGroup(group, dialog.InputText);
    }

    /// <summary>Delete what the group holds with it, or keep it ungrouped (asked).</summary>
    internal static void Disband(IDocumentLibrary library, LibraryGroupViewModel group, Window? owner)
    {
        var notes = group.Kind == EditorDocumentKind.Note;
        var result = ModernDialog.Show(owner, LocalizationService.GetString("DisbandGroup"), LocalizationService.GetString("DisbandGroupPrompt"),
            ModernDialogTone.Danger, LocalizationService.GetString(notes ? "DeleteGroupNotes" : "DeleteGroupItems"), LocalizationService.GetString("Cancel"),
            LocalizationService.GetString(notes ? "KeepNotesUngrouped" : "KeepItemsUngrouped"));
        if (result == ModernDialogResult.Cancel) return;
        library.DisbandGroup(group, deleteItems: result == ModernDialogResult.Primary);
    }

    // After the menu has closed and given the keyboard back.
    private static void Later(Action action) => Application.Current.Dispatcher.BeginInvoke(action, DispatcherPriority.Input);
}
