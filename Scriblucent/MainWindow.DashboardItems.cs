using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Controls;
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

    internal void OpenDashboardItem(object? item, bool background = false)
    {
        switch (item)
        {
            case NoteCardViewModel note when background: EditorWorkspace.OpenNoteInBackground(note); break;
            case NoteCardViewModel note: EditorWorkspace.OpenNote(note); break;
            case FlashcardSetViewModel set: EditorWorkspace.OpenFlashcards(set.Document, background: background); break;
            case QuizViewModel quiz: EditorWorkspace.OpenQuiz(quiz.Document, background: background); break;
            case MindMapViewModel map: EditorWorkspace.OpenMindMap(map.Document, background: background); break;
        }
    }

    private static (EditorDocumentKey Key, string Title)? Identify(object? item) => item switch
    {
        NoteCardViewModel note => (new(EditorDocumentKind.Note, note.Document.Id), note.Title),
        FlashcardSetViewModel set => (new(EditorDocumentKind.Flashcards, set.Document.Id), set.Title),
        QuizViewModel quiz => (new(EditorDocumentKind.Quiz, quiz.Document.Id), quiz.Title),
        MindMapViewModel map => (new(EditorDocumentKind.MindMap, map.Document.Id), map.Title),
        _ => null
    };

    /// <summary>One item's name, in the rename dialog the selection uses.</summary>
    private void RenameDashboardItem(MainViewModel vm, object item)
    {
        if (Identify(item) is not { } target) return;
        var (key, title) = target;
        var dialog = new BulkRenameDialog([new RenameTarget(key.Id, EditorWorkspace.CurrentTitle(key, title))]) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Changes.FirstOrDefault(change => change.Id == key.Id) is not { } change) return;
        // A page's new name can be undone.
        if (!(key.Kind == EditorDocumentKind.Note ? vm.RenamePage(key.Id, change.After) : vm.TryRenameDashboardItem(item, change)))
        {
            ModernDialog.ShowError(this, LocalizationService.GetString("Error"), LocalizationService.GetString("RenameSaveFailed")); return;
        }
        EditorWorkspace.ApplyRenamedTitles(key.Kind, dialog.Changes);
    }

    /// <summary>Asks, then moves one item to the trash.</summary>
    private void DeleteDashboardItem(MainViewModel vm, object item)
    {
        switch (item)
        {
            // A page with subpages asks by itself, with how many go along.
            case NoteCardViewModel note:
                if (vm.PageHierarchy().Children(note.Document.Id).Count > 0 || MainViewModel.ConfirmPageTrash(this, 1)) note.DeleteCommand.Execute(null);
                break;
            case FlashcardSetViewModel set: if (Confirmed("DeleteFlashcardSet", set.Title)) vm.RequestDeleteFlashcardSet(set); break;
            case QuizViewModel quiz: if (Confirmed("DeleteQuiz", quiz.Title)) vm.RequestDeleteQuiz(quiz); break;
            case MindMapViewModel map: if (Confirmed("DeleteMindMap", map.Title)) vm.RequestDeleteMindMap(map); break;
        }
        bool Confirmed(string key, string title) => ModernDialog.ConfirmDanger(this, LocalizationService.GetString(key),
            string.Format(LocalizationService.GetString(key + "ConfirmationFormat"), title), LocalizationService.GetString("Confirm"));
    }

    internal void OpenItemInNewTabMenuItem_Click(object sender, RoutedEventArgs e)
        => OpenDashboardItem((sender as FrameworkElement)?.DataContext, background: true);

    internal void RenameItemMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && (sender as FrameworkElement)?.DataContext is { } item) RenameDashboardItem(vm, item);
    }

    // ---- Middle button -------------------------------------------------------------------------

    private object? _middlePress;

    /// <summary>The item whose card (or recent button) this is part of; null away from them.</summary>
    private static object? DashboardItemAt(DependencyObject? source, out CollectionSelectionFrame? frame)
    {
        for (frame = null; source is not null; source = EditorSelectionInput.Parent(source))
        {
            if (source is CollectionSelectionFrame card && Identify(card.DataContext) is not null) { frame = card; return card.DataContext; }
            if (source is Button { Tag: { } tag } && Identify(tag) is not null) return tag;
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
        // One history with the pages tree. Its steps are pages': elsewhere they would change out of sight.
        if (e.Key is Key.Z or Key.Y && modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift) && vm.ActiveDashboard == "Notes")
        {
            if (InTextField(e)) return;
            try { if (e.Key == Key.Y || modifiers.HasFlag(ModifierKeys.Shift)) vm.RedoPageStep(); else vm.UndoPageStep(); }
            catch (System.IO.IOException error) { PageActionMenu.ShowError(this, error); }
            e.Handled = true; return;
        }
        if (e.OriginalSource is not CollectionSelectionFrame card || Identify(card.DataContext) is null) return;
        switch (e.Key)
        {
            case Key.Enter when modifiers is ModifierKeys.None or ModifierKeys.Control: OpenDashboardItem(card.DataContext, background: modifiers == ModifierKeys.Control); break;
            case Key.F2 when modifiers == ModifierKeys.None: RenameDashboardItem(vm, card.DataContext); break;
            case Key.Delete when modifiers == ModifierKeys.None && !vm.DashboardSelection.IsActive: DeleteDashboardItem(vm, card.DataContext); break;
            default: return;
        }
        e.Handled = true;
    }
}
