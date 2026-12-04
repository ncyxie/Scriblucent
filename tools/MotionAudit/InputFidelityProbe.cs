using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

internal static partial class Program
{
    /// <summary>
    /// Whether posted window messages (<see cref="PostedInput"/>) act as a person's input: hover
    /// that stays while the pointer rests, clicks, Ctrl held during a click, a captured drag that
    /// reads the posted positions, and the wheel. The scenario probes rely on all of it.
    /// </summary>
    private static void ProbeInputFidelity()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failures.Add(what); }

        var a = new Button { Content = "A", Width = 120, Height = 40, Margin = new Thickness(10) };
        var b = new Button { Content = "B", Width = 120, Height = 40, Margin = new Thickness(10) };
        var pad = new Border { Width = 300, Height = 160, Background = Brushes.LightGray, Margin = new Thickness(10) };
        var list = new ListBox { Height = 120, ItemsSource = Enumerable.Range(0, 200).Select(i => "Row " + i).ToList() };
        var panel = new StackPanel(); panel.Children.Add(a); panel.Children.Add(b); panel.Children.Add(pad); panel.Children.Add(list);
        var window = new Window { Content = panel, Width = 420, Height = 520, Left = 80, Top = 60, Title = "Input fidelity" };
        _app.MainWindow = window; window.Show();
        NoteMotionNative.BringToForeground(window); Pump(400);
        var input = new PostedInput(Pump);
        int enters = 0, leaves = 0, clicks = 0; ModifierKeys clickModifiers = ModifierKeys.None;
        a.MouseEnter += (_, _) => enters++; a.MouseLeave += (_, _) => leaves++;
        b.Click += (_, _) => { clicks++; clickModifiers = Keyboard.Modifiers; };

        input.Move(a, new Point(60, 20));
        Check(a.IsMouseOver && enters == 1, $"hover arrives (IsMouseOver={a.IsMouseOver}, enters={enters})");
        Pump(700);
        Check(a.IsMouseOver && leaves == 0, $"hover stays while resting (IsMouseOver={a.IsMouseOver}, leaves={leaves})");
        var position = Mouse.GetPosition(a);
        Check(Math.Abs(position.X - 60) < 1.5 && Math.Abs(position.Y - 20) < 1.5, $"Mouse.GetPosition outside events reads the posted point ({position.X:0.#},{position.Y:0.#})");

        input.Move(b, new Point(60, 20), steps: 6);
        Check(!a.IsMouseOver && leaves == 1 && b.IsMouseOver, $"hover moves to the next control (a={a.IsMouseOver}, leaves={leaves}, b={b.IsMouseOver})");

        input.Click(b, new Point(60, 20));
        Check(clicks == 1 && clickModifiers == ModifierKeys.None, $"click (clicks={clicks}, modifiers={clickModifiers})");
        input.Modifiers = ModifierKeys.Control;
        input.Click(b, new Point(60, 20));
        input.Modifiers = ModifierKeys.None;
        Check(clicks == 2 && clickModifiers == ModifierKeys.Control, $"Ctrl+click (clicks={clicks}, modifiers={clickModifiers})");
        Check(Keyboard.Modifiers == ModifierKeys.None, "Ctrl let go afterwards");

        // A captured drag: the handler reads positions while the button is held.
        var seen = new List<Point>(); var captured = false; var released = false;
        pad.MouseLeftButtonDown += (_, e) => { captured = pad.CaptureMouse(); seen.Add(e.GetPosition(pad)); };
        pad.MouseMove += (_, e) => { if (pad.IsMouseCaptured) seen.Add(e.GetPosition(pad)); };
        pad.MouseLeftButtonUp += (_, e) => { seen.Add(e.GetPosition(pad)); pad.ReleaseMouseCapture(); released = true; };
        // Carried beyond the pad and the window's edge: capture keeps the moves coming.
        input.Drag(pad, new Point(20, 20), new Point(380, 140), steps: 10);
        var last = seen.LastOrDefault();
        Check(captured && released && !pad.IsMouseCaptured, $"drag captures and releases (captured={captured}, released={released})");
        Check(seen.Count >= 10, $"drag sees every step ({seen.Count} positions)");
        Check(Math.Abs(last.X - 380) < 1.5 && Math.Abs(last.Y - 140) < 1.5, $"drag reads the posted end point ({last.X:0.#},{last.Y:0.#})");
        var monotonic = seen.Zip(seen.Skip(1)).All(p => p.Second.X >= p.First.X - .5);
        Check(monotonic, "drag positions follow the path");

        // The wheel scrolls the list under the pointer.
        var viewer = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<ScrollViewer>().First();
        input.Move(list, new Point(100, 60));
        input.Wheel(list, new Point(100, 60), -120, 200);
        Check(viewer.VerticalOffset > 0, $"wheel scrolls the list (offset={viewer.VerticalOffset:0.#})");

        // A list row under the pointer reports hover, as row templates rely on.
        input.Move(list, new Point(100, 10)); Pump(100);
        var hovered = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<ListBoxItem>().Count(i => i.IsMouseOver);
        Check(hovered == 1, $"one list row hovered ({hovered})");

        // Keys reach the focused list.
        list.SelectedIndex = 0; ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0))?.Focus(); Pump(60);
        input.Key(list, Key.Down); input.Key(list, Key.Down);
        Check(list.SelectedIndex == 2, $"keys reach the list (selected={list.SelectedIndex})");

        // Leaving the window ends hover.
        input.Move(b, new Point(60, 20)); input.Leave();
        Check(!b.IsMouseOver, $"leaving ends hover (b={b.IsMouseOver})");

        // A popup is its own window: hover and click reach it the same way.
        var inPopup = new Button { Content = "In popup", Width = 140, Height = 40 }; var popupClicks = 0; inPopup.Click += (_, _) => popupClicks++;
        var popup = new System.Windows.Controls.Primitives.Popup { Child = new Border { Background = Brushes.White, Padding = new Thickness(10), Child = inPopup }, PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = true, AllowsTransparency = true };
        panel.Children.Add(popup); popup.IsOpen = true; Pump(200);
        input.Move(inPopup, new Point(70, 20));
        Check(inPopup.IsMouseOver, $"hover reaches a popup ({inPopup.IsMouseOver})");
        input.Click(inPopup, new Point(70, 20));
        Check(popupClicks == 1, $"click reaches a popup ({popupClicks})");
        popup.IsOpen = false; Pump(100);

        // Right-click opens a context menu, and its item takes a click.
        var chosen = 0; var item = new MenuItem { Header = "Rename" }; item.Click += (_, _) => chosen++;
        a.ContextMenu = new ContextMenu(); a.ContextMenu.Items.Add(item);
        input.RightClick(a, new Point(60, 20), 400);
        Check(a.ContextMenu.IsOpen, $"right-click opens the menu ({a.ContextMenu.IsOpen})");
        if (a.ContextMenu.IsOpen) { input.Move(item, new Point(30, 10)); Pump(150); input.Click(item, new Point(30, 10), 300); }
        Check(chosen == 1 && !a.ContextMenu.IsOpen, $"menu item takes a click (chosen={chosen}, open={a.ContextMenu.IsOpen})");

        window.Close(); Pump(100);
        Console.WriteLine(failures.Count == 0 ? "Input fidelity: all checks passed" : $"Input fidelity: {failures.Count} failed");
        if (failures.Count > 0) throw new Exception("Posted input is not faithful: " + string.Join("; ", failures));
    }
}
