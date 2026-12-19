using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows;
using Scriblucent.Models;
using Scriblucent.ViewModels;

/// <summary>What every probe of the side panel needs: its rows and where they are on screen, the
/// menus and tips that are open, pictures, and the pages to fill it with.</summary>
internal static class PageTreeHands
{
    internal static Point Middle(FrameworkElement element) => new(element.ActualWidth / 2, element.ActualHeight / 2);

    /// <summary>An element and all that is drawn in it.</summary>
    internal static IEnumerable<DependencyObject> Below(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Below(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    /// <summary>Everything of a type in any window or popup: a menu and a tip are in windows of their own.</summary>
    internal static IEnumerable<T> Anywhere<T>() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null).SelectMany(Below).OfType<T>();
    internal static ContextMenu? OpenedMenu() => Anywhere<ContextMenu>().FirstOrDefault(m => m.IsOpen);
    internal static ToolTip? OpenedTip() => Anywhere<ToolTip>().FirstOrDefault(t => t.IsOpen);

    internal static PageRow Row(this PageTreeModel model, string title, PageRowKind kind) => model.Rows.First(r => r.Kind == kind && r.Title == title);

    /// <summary>A row as drawn, scrolled into sight first.</summary>
    internal static FrameworkElement FaceOf(this ListBox list, PageRow row)
    {
        list.ScrollIntoView(row); list.UpdateLayout();
        var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
        return (FrameworkElement)VisualTreeHelper.GetChild((ContentPresenter)item.Template.FindName("Body", item), 0);
    }

    /// <summary>A point on a row: x from its left (negative: from its right), y as a fraction of its height.</summary>
    internal static Point PointOn(this ListBox list, PageRow row, double x, double y)
    {
        var face = list.FaceOf(row);
        return face.TranslatePoint(new Point(x < 0 ? face.ActualWidth + x : x, face.ActualHeight * y), list);
    }

    internal static T Private<T>(this Scriblucent.EditorWorkspaceWindow window, string name)
        => (T)typeof(Scriblucent.EditorWorkspaceWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    internal static void Check(this List<string> failures, bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); Console.Out.Flush();
        if (!ok) failures.Add(what);
    }

    internal static NoteDocument AddPage(this List<NoteDocument> notes, string title, NoteDocument? parent, Guid? group)
    {
        var note = new NoteDocument { Title = title, ParentNoteId = parent?.Id, GroupId = parent?.GroupId ?? group, Content = "<p>A few lines.</p>" };
        notes.Add(note); return note;
    }
}
