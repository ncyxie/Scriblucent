using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls.PageTree;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent;

/// <summary>The side panel's tabs: notes, flashcards, mind maps and quizzes, in the main sidebar's
/// order and with its icons and its gliding plate. The panel's name, its New and its Trash follow
/// the tab; the tab stays where people left it.</summary>
public partial class EditorWorkspaceWindow
{
    private (RadioButton Tab, EditorDocumentKind Kind, string NameKey)[] _pagesTabs = [];
    private bool _showingTab;

    private void InitializePagesTabs()
    {
        // With notes listed the panel is the pages' own, named as it always was.
        _pagesTabs = [(PagesTabNotes, EditorDocumentKind.Note, "PagesView"), (PagesTabFlashcards, EditorDocumentKind.Flashcards, "FlashcardsDashboard"),
            (PagesTabMindMaps, EditorDocumentKind.MindMap, "MindMapsDashboard"), (PagesTabQuizzes, EditorDocumentKind.Quiz, "QuizzesDashboard")];
        PagesTabNotes.IsChecked = true;
        foreach (var (tab, kind, _) in _pagesTabs) tab.Checked += (_, _) => { if (!_showingTab) ShowPagesTab(kind, animate: true); };
        // What the tab's dot stands for, said on hover (made as it opens: the language may change).
        PagesTabFlashcards.ToolTipOpening += (_, _) =>
        {
            var name = LocalizationService.GetString("FlashcardsDashboard");
            PagesTabFlashcards.ToolTip = _due > 0 ? $"{name} · {PageRowFace.DueText(_due)}" : name;
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel before) before.FlashcardsDueChanged -= DueChanged;
            if (e.NewValue is MainViewModel after) after.FlashcardsDueChanged += DueChanged;
        };
        if (DataContext is MainViewModel current) current.FlashcardsDueChanged += DueChanged;
        Closed += (_, _) => { if (DataContext is MainViewModel vm) vm.FlashcardsDueChanged -= DueChanged; };
        // Cards come due as a day begins: looked at again as people come back to the window.
        Activated += (_, _) => { if (_pagesOpen && _dueDay != DateTime.Today) (DataContext as MainViewModel)?.CheckFlashcardsDue(); };
        PagesTabs.SizeChanged += (_, _) => PlaceTabPlate(animate: false);
        PagesTabs.PreviewKeyDown += (_, e) =>
        {
            var at = Array.FindIndex(_pagesTabs, t => t.Kind == PagesTree.Kind);
            int? to = e.Key switch { Key.Left or Key.Up => at - 1, Key.Right or Key.Down => at + 1, Key.Home => 0, Key.End => _pagesTabs.Length - 1, _ => null };
            if (to is not int next) return;
            e.Handled = true;
            var chosen = _pagesTabs[(next + _pagesTabs.Length) % _pagesTabs.Length].Tab;
            chosen.IsChecked = true;
            Keyboard.Focus(chosen);
        };
    }

    // ---- Cards to review ------------------------------------------------------------------------

    private int _due;
    private DateTime _dueDay;
    private bool _dueQueued;

    /// <summary>The panel shown: the flashcards are read if they were not yet, once things are quiet.</summary>
    private void LookForDue() => Dispatcher.BeginInvoke(() =>
    {
        if (!_pagesOpen || _isWindowClosing || DataContext is not MainViewModel vm) return;
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Flashcards);
        if (_dueDay != DateTime.Today) vm.CheckFlashcardsDue();
        ShowDue(vm);
    }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private void DueChanged(object? sender, EventArgs e)
    {
        if (_dueQueued || !_pagesOpen) return;
        _dueQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _dueQueued = false;
            if (_pagesOpen && DataContext is MainViewModel vm) ShowDue(vm);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ShowDue(MainViewModel vm)
    {
        _due = vm.FlashcardsDue(); _dueDay = DateTime.Today;
        PagesDueDot.Visibility = _due > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(PagesTabFlashcards, _due > 0 ? PageRowFace.DueText(_due) : "");
    }

    /// <summary>Lists a kind, and remembers it.</summary>
    internal void ShowPagesTab(EditorDocumentKind kind, bool animate)
    {
        var (tab, _, nameKey) = _pagesTabs.First(t => t.Kind == kind);
        _showingTab = true; tab.IsChecked = true; _showingTab = false;
        if (PagesTree.Kind != kind)
        {
            _searchPause.Stop();
            PagesTree.ShowKind(kind, _activeSession?.Key.Kind == kind ? _activeSession.Key.Id : null);
            // A search was for the list just left.
            if (PagesSearch.Text.Length > 0) PagesSearch.Clear();
            Say(PagesTitle, TextBlock.TextProperty, nameKey);
            var make = kind.NewKey();
            Say(PagesNewLabel, TextBlock.TextProperty, make);
            Say(PagesNew, ToolTipProperty, make); Say(PagesNew, AutomationProperties.NameProperty, make);
            if (DataContext is MainViewModel vm) vm.PagesPanelKind = kind;
        }
        PlaceTabPlate(animate);
    }

    // Bound, so that a change of language is followed.
    private void Say(FrameworkElement element, DependencyProperty property, string key)
        => element.SetBinding(property, new Binding($"[{key}]") { Source = FindResource("Loc") });

    /// <summary>The plate behind the tab shown glides from tab to tab, as the main sidebar's does.</summary>
    private void PlaceTabPlate(bool animate)
    {
        var tab = _pagesTabs.First(t => t.Kind == PagesTree.Kind).Tab;
        if (tab.ActualWidth <= 0) return;
        var to = tab.TranslatePoint(new Point(), PagesTabs).X;
        var move = UiMotion.EnsureTranslate(PagesTabPlate);
        PagesTabPlate.Width = PagesTabPlate.PaintedWidth = tab.ActualWidth; PagesTabPlate.Height = tab.ActualHeight;
        if (animate && MotionPolicy.Spatial && PagesTabPlate.Visibility == Visibility.Visible)
            SurfaceMotion.AnimateTracks(PagesTabPlate, MotionChannel.Navigation, [new(move, TranslateTransform.XProperty, to, true)], 220, UiMotion.InOutCubic);
        else { SurfaceMotion.Stop(PagesTabPlate); move.X = to; }
        PagesTabPlate.Visibility = Visibility.Visible;
    }
}
