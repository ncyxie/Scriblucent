using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls.PageTree;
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
            var make = PageTreeView.NewLabelKey(kind);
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
