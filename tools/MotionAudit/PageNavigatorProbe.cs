using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static PageTreeHands;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetFocus")] private static extern IntPtr PagesProbeFocus();
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetFocus")] private static extern IntPtr PagesProbeSetFocus(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int PagesProbeClass(IntPtr window, System.Text.StringBuilder name, int size);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int PagesProbeWindowLong(IntPtr window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PagesProbePost(IntPtr window, int message, IntPtr w, IntPtr l);
    /// <summary>
    /// The pages panel beside the documents: a sheet above the native page in a narrow window,
    /// docked beside the workspace in a wide one, back to a sheet when narrowed again, and away
    /// when toggled closed, remembering that it was closed.
    /// </summary>
    private static void ProbePageNavigator()
    {
        // Its own settings, never the user's: opening and closing the pages is remembered there.
        var previousSettings = AppSettingsService.SettingsDirectoryOverride;
        AppSettingsService.SettingsDirectoryOverride = Path.Combine(_output, "page-navigator-settings");
        try { foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadResources(theme);
            var preferences = AppSettingsService.Load(); preferences.NoteNavigatorPinned = false; AppSettingsService.Save(preferences);
            var vm = new MainViewModel(new AppSettings { EnableAutoSave = false, EnableAiFeatures = false }, false, false) { PersistenceDirectoryOverride = Path.Combine(_output, "library") };
            var root = vm.CreateNoteForEditor(); root.Document.Title = "Learning, connected";
            foreach (var title in new[] { "Ideas worth keeping", "Research & references", "Next steps" })
            {
                var child = vm.CreateSubpage(root.Document.Id); child.Document.Title = title; vm.CreateSubpage(child.Document.Id);
            }
            var window = new EditorWorkspaceWindow { DataContext = vm, Width = 1080, Height = 740, Left = 50, Top = 20 };
            T Field<T>(string name) => window.Private<T>(name);
            var side = (Border)window.FindName("PagesSide");
            var host = (FrameworkElement)window.FindName("PagesHost");
            _app.MainWindow = window; window.Show(); window.OpenOrFocusNote(root, vm, false); Pump(2400);

            // Narrow: a sheet above the native page, opened while the note has the keyboard.
            NoteMotionNative.BringToForeground(window); Pump(300);
            var note = Scriblucent.Controls.CollectionSelectionFrame.Descendants(window).OfType<Scriblucent.Controls.WebEditorSurface>().First();
            bool KeysToNote() => HwndSource.FromHwnd(PagesProbeFocus()) is null;
            note.Focus(); Pump(500);
            Console.WriteLine("note focused natively: " + KeysToNote());
            window.ShowPageNavigator(root.Document.Id); Pump(600);
            bool SheetOpen() => typeof(EditorWorkspaceWindow).GetField("_pagesPopup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is Popup { IsOpen: true };
            if (!SheetOpen() || side.Child is not null || side.Width > .5) throw new Exception("Narrow window did not show the pages as a sheet.");
            if ((PresentationSource.FromVisual(host) as HwndSource)?.Handle == new WindowInteropHelper(window).Handle) throw new Exception("The sheet is not hosted above the native editor.");
            string Who(IntPtr h) { var sb = new System.Text.StringBuilder(256); PagesProbeClass(h, sb, 256); return $"{h}:{sb}{(HwndSource.FromHwnd(h) is { } src ? "(wpf " + src.RootVisual?.GetType().Name + ")" : "")}"; }
            // Keys now reach the list: Down moves through the pages.
            PagesProbePost(PagesProbeFocus(), 0x0100 /* WM_KEYDOWN */, new IntPtr(0x28), IntPtr.Zero); Pump(200);
            Console.WriteLine($"after open: native focus {Who(PagesProbeFocus())}, keys reach {System.Windows.Input.Keyboard.FocusedElement}, window active {window.IsActive}");
            if (!window.IsActive) throw new Exception("Giving the sheet the keyboard deactivated the window.");
            if (System.Windows.Input.Keyboard.FocusedElement is not DependencyObject keys || !host.IsAncestorOf(keys)) throw new Exception("Keys do not reach the pages' list.");
            if (KeysToNote()) throw new Exception("The opened sheet left the keyboard with the note beneath it.");
            // The sheet is ordered with its window, not above every window.
            var sheetHandle = ((HwndSource)PresentationSource.FromVisual(host)!).Handle;
            if ((PagesProbeWindowLong(sheetHandle, -20) & 0x8) != 0) throw new Exception("The sheet floats above every window (topmost).");
            // A click on the search after the note had the keyboard: typing reaches the search.
            note.Focus(); Pump(500);
            var search = (TextBox)window.FindName("PagesSearch");
            search.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
            System.Windows.Input.Keyboard.Focus(search); Pump(200);
            PagesProbePost(PagesProbeFocus(), 0x0102 /* WM_CHAR */, new IntPtr('q'), IntPtr.Zero); Pump(300);
            Console.WriteLine($"typed into search: '{search.Text}'");
            if (search.Text != "q") throw new Exception("Typing after a click on the search did not reach it.");
            search.Text = ""; Pump(200);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(host), null, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            var bitmap = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(_output, "pages-" + theme + ".png"))) encoder.Save(stream);
            if (AppSettingsService.Load().NoteNavigatorPinned) throw new Exception("A passing sheet was remembered as open.");
            // The sheet's shadow has its whole falloff: room above it and beside it, inside the popup.
            var card = Field<Grid>("_pagesSheetCard");
            if (card.Margin.Top < 29 || card.Margin.Right < 29) throw new Exception("The sheet's shadow has no room: " + card.Margin);

            // The search's placeholder sits where typed text begins, and its icon at the field's inset.
            {
                var hint = (FrameworkElement)window.FindName("PagesSearchHint");
                search.Text = "x"; Pump(200);
                var caret = search.GetRectFromCharacterIndex(0); var typed = search.TranslatePoint(caret.TopLeft, host).X;
                search.Text = ""; Pump(200);
                var placeholder = hint.TranslatePoint(new Point(), host).X;
                var field = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(search));
                var icon = ((Panel)VisualTreeHelper.GetParent(search)).Children.OfType<FrameworkElement>().First();
                var inset = icon.TranslatePoint(new Point(), field).X;
                Console.WriteLine($"search: typed text at {typed:0.#}, placeholder at {placeholder:0.#}, icon {inset:0.#} into the field");
                if (Math.Abs(typed - placeholder) > 1) throw new Exception("The placeholder does not start where typed text does.");
            }

            // Wide: docked beside the workspace, after the sidebar's motion.
            window.Width = 1500; Pump(900);
            if (SheetOpen() || !ReferenceEquals(side.Child, host) || Math.Abs(side.Width - 272) > .5)
                throw new Exception($"Wide window did not dock the pages: width={side.Width} popup={SheetOpen()}");

            // The header's own way out puts the sheet away (it leaves with its motion).
            window.Width = 1080; Pump(900);
            if (!SheetOpen()) throw new Exception("Narrow window did not return the pages to a sheet.");
            ((Button)window.FindName("PagesHide")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(600);
            if (SheetOpen() || Field<bool>("_pagesOpen") || !ReferenceEquals(side.Child, host)) throw new Exception("The header did not put the sheet away.");
            window.ShowPageNavigator(root.Document.Id); Pump(600);

            // A window reaching past the bottom of the screen's usable area: the card keeps its
            // place (WPF would push an unfitted popup up) and stops short of that edge.
            {
                var work = SystemParameters.WorkArea; var keepTop = window.Top;
                window.Top = work.Bottom - window.Height + 150; Pump(700);
                var face = (FrameworkElement)Field<Border>("_pagesSheetFace");
                var cardTop = face.PointToScreen(new Point()); var sideTop = side.PointToScreen(new Point());
                var dip = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformFromDevice;
                var cardTopDip = dip.Transform(cardTop).Y; var sideTopDip = dip.Transform(sideTop).Y;
                var cardBottomDip = dip.Transform(face.PointToScreen(new Point(0, face.ActualHeight))).Y;
                Console.WriteLine($"low window: card top {cardTopDip - sideTopDip:0.#} below the panel's top, bottom {work.Bottom - cardBottomDip:0.#} above the usable edge");
                if (Math.Abs(cardTopDip - sideTopDip - 7) > 1.5) throw new Exception("The card left its place in a window reaching under the taskbar.");
                if (cardBottomDip > work.Bottom - 8) throw new Exception("The card runs past the screen's usable area.");
                window.Top = keepTop; Pump(500);
            }

            // The app's own window in front (a rename, a confirmation) leaves the sheet open.
            var dialog = new Window { Owner = window, Width = 240, Height = 120, ShowActivated = true, ShowInTaskbar = false };
            dialog.Show(); dialog.Activate(); Pump(500);
            if (!SheetOpen()) throw new Exception("A dialog of the app put the sheet away.");
            dialog.Close(); Pump(300);
            // A click beside the sheet puts it away.
            var away = Field<Scriblucent.Controls.ClickCatcher>("_pagesBeside").Surface;
            away.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent });
            Pump(600);
            if (SheetOpen() || Field<bool>("_pagesOpen")) throw new Exception("A click beside the sheet did not put it away.");
            window.ShowPageNavigator(root.Document.Id); Pump(600);

            // Maximized, resting at the edge: the card is whole (WPF trims a popup over three
            // quarters of the screen's area) and a click beside it still puts it away.
            {
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                window.ShowPageNavigator(root.Document.Id); Pump(300);
                typeof(EditorWorkspaceWindow).GetMethod("ClosePages", hidden)!.Invoke(window, [false, false]); Pump(600);
                window.WindowState = WindowState.Maximized; Pump(900);
                typeof(EditorWorkspaceWindow).GetMethod("Peek", hidden, Type.EmptyTypes)!.Invoke(window, null);
                typeof(EditorWorkspaceWindow).GetMethod("HoldPeek", hidden, Type.EmptyTypes)!.Invoke(window, null); Pump(700);
                if (!SheetOpen()) throw new Exception("The pages did not peek out in a maximized window.");
                var sheet = Field<Grid>("_pagesSheetRoot"); var source = (HwndSource)PresentationSource.FromVisual(sheet)!;
                NoteMotionNative.GetWindowRect(source.Handle, out var shown);
                var wanted = source.CompositionTarget!.TransformToDevice.Transform(new Point(sheet.Width, sheet.Height));
                Console.WriteLine($"maximized: the card's window is {shown.Right - shown.Left}x{shown.Bottom - shown.Top}, wanted {wanted.X:0}x{wanted.Y:0}");
                if (Math.Abs(shown.Bottom - shown.Top - wanted.Y) > 2 || Math.Abs(shown.Right - shown.Left - wanted.X) > 2) throw new Exception("The card is cut off in a maximized window.");
                Field<Scriblucent.Controls.ClickCatcher>("_pagesBeside").Surface.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent });
                Pump(600);
                if (SheetOpen()) throw new Exception("A click beside the card did not put it away in a maximized window.");
                window.WindowState = WindowState.Normal; Pump(700);
                window.ShowPageNavigator(root.Document.Id); Pump(600);
            }

            // Narrow again: back to a sheet.
            window.Width = 1080; Pump(900);
            if (!SheetOpen() || side.Width > .5) throw new Exception("Narrow window did not return the pages to a sheet.");

            // Wide, then toggled closed: away, and remembered.
            window.Width = 1500; Pump(900);
            var tabs = (TabControl)window.FindName("EditorTabs"); var toggle = (Button)tabs.Template.FindName("PagesToggle", tabs);
            void Toggle() { toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(900); }
            Toggle(); window.ShowPageNavigator(root.Document.Id); Pump(900);
            if (!Field<bool>("_pagesOpen") || !AppSettingsService.Load().NoteNavigatorPinned) throw new Exception("Pages opened beside the documents were not remembered.");
            Toggle();
            if (side.Width > .5 || SheetOpen() || Field<bool>("_pagesOpen")) throw new Exception("The toggle did not close the pages.");
            if (AppSettingsService.Load().NoteNavigatorPinned) throw new Exception("Closing the pages was not remembered.");
            window.Close(); Pump(400);
            Console.WriteLine("PASS page navigator " + theme);
        } }
        finally { AppSettingsService.SettingsDirectoryOverride = previousSettings; }
    }
}
