using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetDC")] private static extern IntPtr PagesLookGetDC(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int PagesLookReleaseDC(IntPtr window, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint PagesLookGetPixel(IntPtr dc, int x, int y);
    /// <summary>
    /// Pictures of the page tree where people meet it: the notes dashboard (cards with their
    /// subpages), the navigator opened from the dashboard, and the navigator beside a note in the
    /// editor, as a drawer and pinned. A library with groups and pages three levels deep.
    /// </summary>
    private static void ProbePageTreeLook()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var store = Path.Combine(_output, "pages-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var exams = Guid.NewGuid();
        var notes = new List<NoteDocument>();
        NoteDocument Page(string title, Guid? parent = null, Guid? group = null)
        {
            var note = new NoteDocument { Title = title, ParentNoteId = parent, GroupId = group, Content = "A few lines of text so the card shows a preview of what the page holds." };
            notes.Add(note); return note;
        }
        var cell = Page("Cell biology", group: biology);
        var organelles = Page("Organelles", cell.Id, biology);
        Page("Mitochondria", organelles.Id, biology); Page("Ribosomes", organelles.Id, biology);
        Page("Membranes", cell.Id, biology);
        var genetics = Page("Genetics", group: biology);
        Page("Mendel's laws", genetics.Id, biology);
        var plan = Page("Exam plan", group: exams);
        Page("Week 1", plan.Id, exams); Page("Week 2", plan.Id, exams);
        Page("Reading list"); var journal = Page("Journal"); Page("November", journal.Id); Page("Ideas");
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = notes,
            Groups = [new NoteGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0 }, new NoteGroupData { GroupId = exams, Name = "Exam prep", NameVersion = 1, SortOrder = 1 }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = false };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = 1400, Height = 900, Left = 20, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        var input = new PostedInput(Pump);
        void Shot(Window target, string name)
        {
            NoteMotionNative.BringToForeground(target); Pump(700);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(target).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"pages-{name}-{theme.ToLowerInvariant()}.png"));
        }
        try
        {
            window.Show();
            var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(1500);
            Shot(window, "dashboard");
            // The main sidebar, open, measured: the pages sidebar is built to these numbers.
            {
                vm.ToggleSidebarCommand.Execute(null); Pump(900);
                var chrome = (FrameworkElement)window.FindName("SidebarChrome");
                var rows = Scriblucent.Controls.CollectionSelectionFrame.Descendants(chrome).OfType<System.Windows.Controls.Button>().Where(b => b.IsVisible).ToList();
                foreach (var row in rows.Take(3))
                {
                    var at = row.TranslatePoint(new Point(), chrome);
                    var icon = Scriblucent.Controls.CollectionSelectionFrame.Descendants(row).OfType<Scriblucent.Icons.AppIcon>().FirstOrDefault();
                    var label = Scriblucent.Controls.CollectionSelectionFrame.Descendants(row).OfType<System.Windows.Controls.TextBlock>().FirstOrDefault(t => t.Text.Length > 0);
                    Console.WriteLine($"sidebar row '{label?.Text}': at {at.X:0.#},{at.Y:0.#} size {row.ActualWidth:0.#}x{row.ActualHeight:0.#} margin {row.Margin}; icon x {icon?.TranslatePoint(new Point(), chrome).X:0.#} w {icon?.ActualWidth:0.#}; label x {label?.TranslatePoint(new Point(), chrome).X:0.#} size {label?.FontSize:0.#} weight {label?.FontWeight}");
                }
                foreach (var line in Scriblucent.Controls.CollectionSelectionFrame.Descendants(chrome).OfType<System.Windows.Controls.Separator>().Take(1))
                    Console.WriteLine($"sidebar separator: x {line.TranslatePoint(new Point(), chrome).X:0.#} size {line.ActualWidth:0.#}x{line.ActualHeight:0.#} margin {line.Margin}");
                Console.WriteLine($"sidebar width {chrome.ActualWidth:0.#} padding {((System.Windows.Controls.Border)chrome).Padding}");
                Shot(window, "sidebar-open");
                vm.ToggleSidebarCommand.Execute(null); Pump(900);
            }
            vm.IsCalendarSectionExpanded = false; vm.IsRecentSectionExpanded = false; Pump(1200);
            Shot(window, "cards");

            // The dashboard's pages button.
            window.EditorWorkspace.ShowPageNavigator(); Pump(1500);
            var editor = window.EditorWorkspace.Window!;
            editor.Width = 1180; editor.Height = 740; editor.Left = 60; editor.Top = 20; Pump(600);
            Shot(editor, "from-dashboard");

            // Beside a note: a sheet in a narrow window, docked in a wide one; then the move dialog.
            window.EditorWorkspace.OpenNote(vm.Notes.Single(n => n.Document.Id == organelles.Id)); Pump(2500);
            editor.Width = 1100; Pump(500);
            window.EditorWorkspace.ShowPageNavigator(organelles.Id); Pump(900);
            Shot(editor, "sheet");
            // Launch another note from the floating tree (a click on its row), then open the tree
            // again: the card must come back to exactly the same place.
            {
                var side = (FrameworkElement)editor.FindName("PagesSide");
                var dip = PresentationSource.FromVisual(editor)!.CompositionTarget!.TransformFromDevice;
                T Field<T>(string name) => (T)typeof(EditorWorkspaceWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
                double CardTop()
                {
                    var face = (FrameworkElement)Field<System.Windows.Controls.Border>("_pagesSheetFace");
                    var root = Field<System.Windows.Controls.Grid>("_pagesSheetRoot");
                    var sideAt = dip.Transform(side.PointToScreen(new Point()));
                    var rootAt = dip.Transform(root.PointToScreen(new Point()));
                    Console.WriteLine($"  side at {sideAt.X:0.#},{sideAt.Y:0.#} h {side.ActualHeight:0.#}; root at {rootAt.X:0.#},{rootAt.Y:0.#} size {root.ActualWidth:0.#}x{root.ActualHeight:0.#} (set {root.Width:0.#}x{root.Height:0.#}); face h {face.ActualHeight:0.#}; work {SystemParameters.WorkArea}; window {editor.Left:0.#},{editor.Top:0.#} {editor.ActualWidth:0.#}x{editor.ActualHeight:0.#}");
                    return dip.Transform(face.PointToScreen(new Point())).Y - sideAt.Y;
                }
                var before = CardTop();
                ((System.Windows.Controls.Button)editor.FindName("PagesHide")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(700);
                window.EditorWorkspace.ShowPageNavigator(); Pump(1200);
                Console.WriteLine($"hidden and opened again (no note launched): card top {CardTop():0.#}");
                // A page launched from the card by a click, as a person launches one.
                var treeView = (Scriblucent.Controls.PageTree.PageTreeView)editor.FindName("PagesTree");
                var geneticsRow = treeView.Model!.Rows.First(r => r.Kind == PageRowKind.Page && r.Title == "Genetics");
                input.Click(TreeList(), RowPoint(geneticsRow), 3000);
                var closed = typeof(EditorWorkspaceWindow).GetField("_pagesPopup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor) is not System.Windows.Controls.Primitives.Popup { IsOpen: true };
                Console.WriteLine($"launched '{geneticsRow.Title}': tabs {((System.Windows.Controls.TabControl)editor.FindName("EditorTabs")).Items.Count}, sheet put away {closed}");
                if (!closed) throw new Exception("The card stayed after a page was launched from it.");
                window.EditorWorkspace.ShowPageNavigator(); Pump(1200);
                var after = CardTop();
                Console.WriteLine($"card top below the panel's top: first {before:0.#}, after launching a note {after:0.#}");
                Shot(editor, "sheet-again");
                if (Math.Abs(after - before) > 1) throw new Exception($"The card came back {before - after:0.#} higher after a note was launched from it.");
            }
            editor.Width = 1500; Pump(900);
            window.EditorWorkspace.ShowPageNavigator(organelles.Id); Pump(900);
            Shot(editor, "docked");
            var tree = (Scriblucent.Controls.PageTree.PageTreeView)editor.FindName("PagesTree");
            var model = tree.Model!;
            // Scrolling with the open page in view: its plate is the row's own, and goes with it.
            if (Environment.GetCommandLineArgs().Contains("--scroll"))
            {
                var list = TreeList();
                var glide = (FrameworkElement)list.Template.FindName("GlidePlate", list);
                var viewer = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<System.Windows.Controls.ScrollViewer>().First();
                var current = model.Rows.First(r => r.IsCurrent);
                var worst = 0.0; var frames = 0; var log = new System.Text.StringBuilder();
                void Sample(object? sender, EventArgs e)
                {
                    if (list.ItemContainerGenerator.ContainerFromItem(current) is not System.Windows.Controls.ListBoxItem item) return;
                    var rest = Scriblucent.Controls.CollectionSelectionFrame.Descendants(item).OfType<Scriblucent.Controls.SidebarSelectionSurface>().First(p => p.Name == "RestPlate");
                    var rowY = item.TranslatePoint(new Point(), list).Y; var plateY = rest.TranslatePoint(new Point(), list).Y;
                    if (glide.Visibility == Visibility.Visible || rest.Visibility != Visibility.Visible) worst = Math.Max(worst, 999);
                    worst = Math.Max(worst, Math.Abs(rowY - plateY)); frames++;
                    if (frames <= 40) log.AppendLine($"    offset {viewer.VerticalOffset,6:0.0}  row {rowY,7:0.0}  plate {plateY,7:0.0}  glide {glide.Visibility}");
                }
                System.Windows.Media.CompositionTarget.Rendering += Sample;
                foreach (var delta in new[] { -120, -120, 120, 120 }) { input.Wheel(list, new Point(120, 200), delta, 140); }
                Pump(600);
                System.Windows.Media.CompositionTarget.Rendering -= Sample;
                Console.WriteLine($"scroll: {frames} frames, plate apart from its row by up to {worst:0.0}");
                if (worst > .5) throw new Exception($"The open page's plate left its row while scrolling (up to {worst:0.0}).");
                Console.Write(log);
            }
            // The pages sidebar, measured as the main sidebar was: they must agree.
            {
                var panel = (FrameworkElement)editor.FindName("PagesHost");
                var header = (System.Windows.Controls.Button)editor.FindName("PagesHide");
                double X(FrameworkElement e) => e.TranslatePoint(new Point(), panel).X;
                var headerIcon = Scriblucent.Controls.CollectionSelectionFrame.Descendants(header).OfType<Scriblucent.Icons.AppIcon>().First();
                var headerLabel = Scriblucent.Controls.CollectionSelectionFrame.Descendants(header).OfType<System.Windows.Controls.TextBlock>().First(t => t.Text.Length > 0);
                var list = TreeList();
                var top = model.Rows.First(r => r.Kind == PageRowKind.Page && r.Depth == 0);
                var body = RowBody(top);
                FrameworkElement Part(string name) => Scriblucent.Controls.CollectionSelectionFrame.Descendants(body).OfType<FrameworkElement>().First(e => e.Name == name);
                var rowGrid = Part("Row");
                var topIcon = Part("Icon");
                var topLabel = (System.Windows.Controls.TextBlock)Part("Title");
                var line = Scriblucent.Controls.CollectionSelectionFrame.Descendants(panel).OfType<System.Windows.Controls.Separator>().First(l => l.IsVisible);
                Console.WriteLine($"pages header: x {X(header):0.#} size {header.ActualWidth:0.#}x{header.ActualHeight:0.#}; icon x {X(headerIcon):0.#}; label x {X(headerLabel):0.#} size {headerLabel.FontSize:0.#}");
                Console.WriteLine($"pages row '{top.Title}': x {X(rowGrid):0.#} size {rowGrid.ActualWidth:0.#}x{rowGrid.ActualHeight:0.#}; icon x {X(topIcon):0.#}; label x {X(topLabel):0.#} size {topLabel.FontSize:0.#}");
                Console.WriteLine($"pages separator: x {X(line):0.#} size {line.ActualWidth:0.#}x{line.ActualHeight:0.#}");
                void Same(string what, double pages, double main) { if (Math.Abs(pages - main) > .6) throw new Exception($"The pages sidebar's {what} is {pages:0.#}; it should be {main:0.#}."); }
                Same("header height", header.ActualHeight, 32); Same("header icon x", X(headerIcon), 24); Same("header label x", X(headerLabel), 60);
                Same("label size", headerLabel.FontSize, 12); Same("row height", rowGrid.ActualHeight, 32);
                Same("row icon x", X(topIcon), X(headerIcon)); Same("row label x", X(topLabel), X(headerLabel)); Same("row label size", topLabel.FontSize, 12);
                Same("separator x", X(line), 16); Same("separator thickness", line.ActualHeight, .8); Same("separator right inset", panel.ActualWidth - X(line) - line.ActualWidth, 16);
                Same("row x", X(rowGrid), X(header)); // While the list scrolls, its rows end before the scroll bar's gutter (10), never under the bar.
                var listScrolls = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<System.Windows.Controls.ScrollViewer>().First().ComputedVerticalScrollBarVisibility == Visibility.Visible;
                Same(listScrolls ? "row width, beside the scroll bar" : "row width", rowGrid.ActualWidth, header.ActualWidth - (listScrolls ? 10 : 0));
                foreach (var groupLine in Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<System.Windows.Controls.Separator>().Where(l => l.IsVisible))
                    Same("group line right inset", panel.ActualWidth - X(groupLine) - groupLine.ActualWidth, 16 + (listScrolls ? 10 : 0));
                // The header row on the tab strip's centre line.
                var tabs = (System.Windows.Controls.TabControl)editor.FindName("EditorTabs");
                var toggle = (FrameworkElement)tabs.Template.FindName("PagesToggle", tabs);
                Same("header centre (to the tab strip's buttons)", header.TranslatePoint(new Point(0, header.ActualHeight / 2), editor).Y, toggle.TranslatePoint(new Point(0, toggle.ActualHeight / 2), editor).Y);
                Console.WriteLine("the pages sidebar's measures agree with the main sidebar's");
            }
            // Favorites lead the pages, set apart from the groups.
            {
                var favorites = new[] { "Organelles", "Exam plan" }.Select(t => vm.Notes.Single(n => n.Document.Title == t)).ToList();
                foreach (var card in favorites) card.TogglePinCommand.Execute(null);
                Pump(900);
                var rows = model.Rows.ToList();
                Console.WriteLine("favorites: " + string.Join(", ", rows.Take(4).Select(r => $"[{r.Kind}] {r.Title}")));
                if (rows[0].Kind != PageRowKind.FavoritesHeader || rows[1].Kind != PageRowKind.Favorite || rows[2].Kind != PageRowKind.Favorite
                    || rows[3].Kind != PageRowKind.Group || !rows[3].SeparatorBefore)
                    throw new Exception("Favorites do not lead the pages panel, set apart from the groups.");
                Shot(editor, "favorites");
                foreach (var card in favorites) card.TogglePinCommand.Execute(null);
                Pump(600);
            }
            var mitochondria = notes.Single(n => n.Title == "Mitochondria");
            window.EditorWorkspace.OpenNote(vm.Notes.Single(n => n.Document.Id == mitochondria.Id)); Pump(2000);
            Shot(editor, "breadcrumb");

            // "Move to…" as people reach it: the row's menu, then the item. With --frames, a few
            // screen pixels are sampled while the dialog arrives, to see whether it shows,
            // vanishes and shows again.
            {
                var frames = Environment.GetCommandLineArgs().Contains("--frames");
                var row = model.Rows.First(r => r.Kind == PageRowKind.Page && r.Id == mitochondria.Id);
                TreeList().ScrollIntoView(row); Pump(300);
                input.RightClick(TreeList(), RowPoint(row), 500);
                var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).OfType<System.Windows.Media.Visual>()
                    .SelectMany(v => Scriblucent.Controls.CollectionSelectionFrame.Descendants(v).OfType<System.Windows.Controls.ContextMenu>()).First(m => m.IsOpen);
                var moveItem = menu.Items.OfType<System.Windows.Controls.MenuItem>().First(m => (string)m.Header == LocalizationService.GetString("MoveTo"));
                NoteMotionNative.GetWindowRect(new WindowInteropHelper(editor).Handle, out var area);
                var points = new[] { (Name: "dialog", X: (area.Left + area.Right) / 2, Y: (area.Top + area.Bottom) / 2),
                    (Name: "pages", X: area.Left + 90, Y: area.Top + 300), (Name: "note", X: area.Right - 200, Y: area.Bottom - 200) };
                var samples = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var sampling = frames; var started = System.Diagnostics.Stopwatch.StartNew();
                var sampler = new System.Threading.Thread(() =>
                {
                    var dc = PagesLookGetDC(IntPtr.Zero); string last = "";
                    while (Volatile.Read(ref sampling))
                    {
                        var line = string.Join(" ", points.Select(p => { var c = PagesLookGetPixel(dc, p.X, p.Y); return $"{p.Name}={((c & 0xFF) + ((c >> 8) & 0xFF) + ((c >> 16) & 0xFF)) / 3,3}"; }));
                        if (line != last) { samples.Enqueue($"{started.ElapsedMilliseconds,5} ms  {line}"); last = line; }
                        System.Threading.Thread.Sleep(2);
                    }
                    PagesLookReleaseDC(IntPtr.Zero, dc);
                }) { IsBackground = true };
                if (frames) sampler.Start();
                var shown = false;
                var closer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
                closer.Tick += (_, _) =>
                {
                    closer.Stop(); Volatile.Write(ref sampling, false);
                    var dialog = Application.Current.Windows.OfType<Scriblucent.Views.PageMoveDialog>().FirstOrDefault();
                    if (dialog is null) return;
                    shown = true;
                    NoteMotionNative.GetWindowRect(new WindowInteropHelper(editor).Handle, out var r);
                    NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"pages-move-{theme.ToLowerInvariant()}.png"));
                    dialog.Close();
                };
                closer.Start();
                input.Move(moveItem, new Point(30, 10)); Pump(100); input.Click(moveItem, new Point(30, 10), 2400);
                if (frames) sampler.Join(500);
                if (!shown) throw new Exception("The row's menu Move to… showed no Move dialog.");
                if (frames)
                {
                    Console.WriteLine("screen changes after the menu item (" + theme + "):");
                    foreach (var sample in samples) Console.WriteLine("  " + sample);
                }
            }
            Console.WriteLine("PASS captured the page tree in the " + theme + " theme");
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            window.EditorWorkspace.Window?.Close(); Pump(300);
            CloseLoadingWindow(window);
            AppSettingsService.SettingsDirectoryOverride = null;
        }

        // The tree's list, and a point on a row, for clicks where a person clicks.
        System.Windows.Controls.ListBox TreeList()
            => (System.Windows.Controls.ListBox)((Scriblucent.Controls.PageTree.PageTreeView)window.EditorWorkspace.Window!.FindName("PagesTree")).FindName("List");
        System.Windows.Controls.ContentPresenter RowBody(PageRow row)
        {
            var list = TreeList();
            var item = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            return (System.Windows.Controls.ContentPresenter)item.Template.FindName("Body", item);
        }
        Point RowPoint(PageRow row)
        {
            var body = RowBody(row);
            return body.TranslatePoint(new Point(120, body.ActualHeight / 2), TreeList());
        }
    }
}
