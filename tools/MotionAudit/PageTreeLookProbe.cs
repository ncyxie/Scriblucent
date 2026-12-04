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
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var list = (System.Windows.Controls.ListBox)tree.FindName("Rows");
                var target = list.Items.Cast<PageNavigatorModel.Row>().First(r => r.Title == "Genetics");
                var item = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target);
                var row = Scriblucent.Controls.CollectionSelectionFrame.Descendants(item).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton");
                row.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Pump(3000);
                var closed = typeof(EditorWorkspaceWindow).GetField("_pagesPopup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor) is not System.Windows.Controls.Primitives.Popup { IsOpen: true };
                Console.WriteLine($"launched '{target.Title}': tabs {((System.Windows.Controls.TabControl)editor.FindName("EditorTabs")).Items.Count}, sheet put away {closed}");
                window.EditorWorkspace.ShowPageNavigator(); Pump(1200);
                var after = CardTop();
                Console.WriteLine($"card top below the panel's top: first {before:0.#}, after launching a note {after:0.#}");
                Shot(editor, "sheet-again");
                if (Math.Abs(after - before) > 1) throw new Exception($"The card came back {before - after:0.#} higher after a note was launched from it.");
            }
            editor.Width = 1500; Pump(900);
            window.EditorWorkspace.ShowPageNavigator(organelles.Id); Pump(900);
            Shot(editor, "docked");
            // Scrolling with the open page in view: its glow must travel exactly with its row.
            if (Environment.GetCommandLineArgs().Contains("--scroll"))
            {
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var list = (System.Windows.Controls.ListBox)tree.FindName("Rows");
                var plate = (FrameworkElement)list.Template.FindName("CurrentPlate", list);
                var viewer = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<System.Windows.Controls.ScrollViewer>().First();
                var current = list.Items.Cast<PageNavigatorModel.Row>().First(r => r.IsCurrent);
                var worst = 0.0; var frames = 0; var log = new System.Text.StringBuilder();
                void Sample(object? sender, EventArgs e)
                {
                    if (list.ItemContainerGenerator.ContainerFromItem(current) is not System.Windows.Controls.ListBoxItem item) return;
                    var face = Scriblucent.Controls.CollectionSelectionFrame.Descendants(item).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton");
                    var rest = Scriblucent.Controls.CollectionSelectionFrame.Descendants(item).OfType<Scriblucent.Controls.SidebarSelectionSurface>().First(p => p.Name == "RestPlate");
                    var rowY = face.TranslatePoint(new Point(), list).Y; var plateY = rest.TranslatePoint(new Point(), list).Y;
                    if (plate.Visibility == Visibility.Visible || rest.Visibility != Visibility.Visible) worst = Math.Max(worst, 999);
                    worst = Math.Max(worst, Math.Abs(rowY - plateY)); frames++;
                    if (frames <= 40) log.AppendLine($"    offset {viewer.VerticalOffset,6:0.0}  row {rowY,7:0.0}  glow {plateY,7:0.0}  visible {plate.Visibility}");
                }
                System.Windows.Media.CompositionTarget.Rendering += Sample;
                foreach (var delta in new[] { -120, -120, 120, 120 })
                {
                    viewer.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                    Pump(140);
                }
                Pump(600);
                System.Windows.Media.CompositionTarget.Rendering -= Sample;
                Console.WriteLine($"scroll: {frames} frames, glow apart from its row by up to {worst:0.0}");
                if (worst > .5) throw new Exception($"The open page's glow left its row while scrolling (up to {worst:0.0}).");
                Console.Write(log);
            }
            // The pages sidebar, measured as the main sidebar was: they must agree.
            {
                var panel = (FrameworkElement)editor.FindName("PagesHost");
                var header = (System.Windows.Controls.Button)editor.FindName("PagesHide");
                double X(FrameworkElement e) => e.TranslatePoint(new Point(), panel).X;
                var headerIcon = Scriblucent.Controls.CollectionSelectionFrame.Descendants(header).OfType<Scriblucent.Icons.AppIcon>().First();
                var headerLabel = Scriblucent.Controls.CollectionSelectionFrame.Descendants(header).OfType<System.Windows.Controls.TextBlock>().First(t => t.Text.Length > 0);
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var rowsList = (System.Windows.Controls.ListBox)tree.FindName("Rows");
                var top = rowsList.Items.Cast<PageNavigatorModel.Row>().First(r => !r.IsGroup && r.Depth == 0);
                var topItem = (System.Windows.Controls.ListBoxItem)rowsList.ItemContainerGenerator.ContainerFromItem(top);
                var topButton = Scriblucent.Controls.CollectionSelectionFrame.Descendants(topItem).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton");
                var topIcon = (FrameworkElement)Scriblucent.Controls.CollectionSelectionFrame.Descendants(topButton).OfType<Scriblucent.Icons.AppIcon>().First(i => i.Name == "PageIcon");
                var topLabel = Scriblucent.Controls.CollectionSelectionFrame.Descendants(topButton).OfType<System.Windows.Controls.TextBlock>().First(t => t.Name == "PageTitle");
                var line = Scriblucent.Controls.CollectionSelectionFrame.Descendants(panel).OfType<System.Windows.Controls.Separator>().First(l => l.IsVisible);
                Console.WriteLine($"pages header: x {X(header):0.#} size {header.ActualWidth:0.#}x{header.ActualHeight:0.#}; icon x {X(headerIcon):0.#}; label x {X(headerLabel):0.#} size {headerLabel.FontSize:0.#}");
                Console.WriteLine($"pages row '{top.Title}': x {X(topButton):0.#} size {topButton.ActualWidth:0.#}x{topButton.ActualHeight:0.#}; icon x {X(topIcon):0.#}; label x {X(topLabel):0.#} size {topLabel.FontSize:0.#}");
                Console.WriteLine($"pages separator: x {X(line):0.#} size {line.ActualWidth:0.#}x{line.ActualHeight:0.#}");
                void Same(string what, double pages, double main) { if (Math.Abs(pages - main) > .6) throw new Exception($"The pages sidebar's {what} is {pages:0.#}; it should be {main:0.#}."); }
                Same("header height", header.ActualHeight, 32); Same("header icon x", X(headerIcon), 24); Same("header label x", X(headerLabel), 60);
                Same("label size", headerLabel.FontSize, 12); Same("row height", topButton.ActualHeight, 32);
                Same("row icon x", X(topIcon), 24); Same("row label x", X(topLabel), 60); Same("row label size", topLabel.FontSize, 12);
                Same("separator x", X(line), 16); Same("separator thickness", line.ActualHeight, .8); Same("separator right inset", panel.ActualWidth - X(line) - line.ActualWidth, 16);
                Same("row width", topButton.ActualWidth, header.ActualWidth);
                foreach (var groupLine in Scriblucent.Controls.CollectionSelectionFrame.Descendants(rowsList).OfType<System.Windows.Controls.Separator>().Where(l => l.IsVisible))
                    Same("group line right inset", panel.ActualWidth - X(groupLine) - groupLine.ActualWidth, 16);
                // The header row on the tab strip's centre line.
                var tabs = (System.Windows.Controls.TabControl)editor.FindName("EditorTabs");
                var toggle = (FrameworkElement)tabs.Template.FindName("PagesToggle", tabs);
                Same("header centre (to the tab strip's buttons)", header.TranslatePoint(new Point(0, header.ActualHeight / 2), editor).Y, toggle.TranslatePoint(new Point(0, toggle.ActualHeight / 2), editor).Y);
            }
            // The pointer resting on "Cell biology": its surface, the light, its chevron and actions.
            {
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var list = (System.Windows.Controls.ListBox)tree.FindName("Rows");
                var rowButton = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<System.Windows.Controls.Button>()
                    .First(b => b.Name == "RowButton" && (b.DataContext as PageNavigatorModel.Row)?.Page.Id == cell.Id);
                var face = Scriblucent.Controls.CollectionSelectionFrame.Descendants(rowButton).OfType<Scriblucent.Controls.InteractionSurface>().First();
                face.AnimateState(true, false, false);
                typeof(Scriblucent.Controls.NotePagesView).GetMethod("ShowRowDetails", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, [rowButton, true, false]);
                var point = rowButton.TranslatePoint(new Point(120, rowButton.ActualHeight / 2), list);
                typeof(Scriblucent.Behaviors.CommandLightBehavior).GetMethod("PreviewPointer", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [list, point, true]);
                Pump(400);
                Shot(editor, "hover");
                face.AnimateState(false, false, false);
                typeof(Scriblucent.Controls.NotePagesView).GetMethod("ShowRowDetails", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, [rowButton, false, false]);
                typeof(Scriblucent.Behaviors.CommandLightBehavior).GetMethod("PreviewPointer", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [list, point, false]);

                // Choosing several pages: each checkbox stands centred where its row's icon was, and a
                // hovered row shows no actions over it.
                {
                    var model = tree.Navigator!;
                    model.Begin(cell.Id); model.Toggle(organelles.Id); Pump(500);
                    foreach (var (id, name) in new[] { (cell.Id, "Cell biology"), (organelles.Id, "Organelles") })
                    {
                        var r = list.Items.Cast<PageNavigatorModel.Row>().First(x => x.Page.Id == id);
                        var it = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(r);
                        var btn = Scriblucent.Controls.CollectionSelectionFrame.Descendants(it).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton");
                        var box = Scriblucent.Controls.CollectionSelectionFrame.Descendants(it).OfType<Scriblucent.Controls.CollectionSelectionToggle>().First();
                        var boxCentre = box.TranslatePoint(new Point(box.ActualWidth / 2, box.ActualHeight / 2), btn);
                        var iconCentre = new Point(Math.Min(r.Depth, 12) * 16 + 24, btn.ActualHeight / 2);
                        var boxFace = Scriblucent.Controls.CollectionSelectionFrame.Descendants(box).OfType<System.Windows.Controls.Border>().First(e => e.Name == "SelectionBox");
                        var faceSize = boxFace.TransformToVisual(btn).TransformBounds(new Rect(boxFace.RenderSize)).Size;
                        Console.WriteLine($"select '{name}': checkbox centre {boxCentre.X:0.#},{boxCentre.Y:0.#}; icon column centre {iconCentre.X:0.#},{iconCentre.Y:0.#}; box {faceSize.Width:0.#}x{faceSize.Height:0.#}");
                        if (Math.Abs(faceSize.Width - 16) > .6) throw new Exception($"The row's checkbox is {faceSize.Width:0.#} wide; a row's icon is 16.");
                        if (Math.Abs(boxCentre.X - iconCentre.X) > .6 || Math.Abs(boxCentre.Y - iconCentre.Y) > .6)
                            throw new Exception($"The checkbox of '{name}' is not centred where its icon was.");
                    }
                    // While choosing, a click anywhere on a page toggles it and opens nothing.
                    var tabs = (System.Windows.Controls.TabControl)editor.FindName("EditorTabs"); var tabCount = tabs.Items.Count;
                    var membranes = list.Items.Cast<PageNavigatorModel.Row>().First(x => x.Title == "Membranes");
                    var membranesItem = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(membranes);
                    Scriblucent.Controls.CollectionSelectionFrame.Descendants(membranesItem).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton")
                        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(300);
                    if (!model.Contains(membranes.Page.Id) || tabs.Items.Count != tabCount) throw new Exception("A click on a page while choosing did not toggle it (or opened it).");
                    Console.WriteLine($"select: a click toggled '{membranes.Title}' (now {model.Count} chosen, tabs unchanged)");
                    // Delete, then Cancel: the choice stays.
                    RespondToWorkspaceDialogs(ModernDialogResult.None);
                    tree.TrashSelection(); Pump(600);
                    if (!model.IsActive || model.Count != 3 || vm.Notes.All(n => n.Document.Id != membranes.Page.Id)) throw new Exception("Cancelling the delete dropped the choice (or deleted).");
                    Console.WriteLine($"select: delete cancelled, still choosing {model.Count}");
                    typeof(Scriblucent.Controls.NotePagesView).GetMethod("ShowRowDetails", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, [rowButton, true, false]);
                    face.AnimateState(true, false, false); Pump(300);
                    var acts = (FrameworkElement)((FrameworkElement)rowButton.Content).FindName("Actions");
                    if (acts.IsVisible && acts.Opacity > 0) throw new Exception("A hovered row shows its actions while pages are being chosen.");
                    Shot(editor, "select");
                    face.AnimateState(false, false, false);
                    typeof(Scriblucent.Controls.NotePagesView).GetMethod("ShowRowDetails", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, [rowButton, false, false]);
                    model.End(); Pump(300);
                }

                // Keyboard focus on a group's label and on a page, each also under the pointer:
                // the focus rim must trace the same contour the hover surface fills.
                foreach (var (target, name) in new[] { (Guid.Empty, "focus-group"), (cell.Id, "focus-page") })
                {
                    var row = list.Items.Cast<PageNavigatorModel.Row>().First(r => target == Guid.Empty ? r.IsGroup && r.GroupBrush is null : r.Page.Id == target);
                    list.SelectedItem = row;
                    var item = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                    System.Windows.Input.Keyboard.Focus(item);
                    var button = Scriblucent.Controls.CollectionSelectionFrame.Descendants(item).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton");
                    var surface = Scriblucent.Controls.CollectionSelectionFrame.Descendants(button).OfType<Scriblucent.Controls.InteractionSurface>().First();
                    surface.AnimateState(true, false, false); Pump(400);
                    var rim = (FrameworkElement)item.Template.FindName("Surface", item);
                    var a = rim.TransformToAncestor(editor).TransformBounds(new Rect(rim.RenderSize));
                    var b = surface.TransformToAncestor(editor).TransformBounds(new Rect(surface.RenderSize));
                    Console.WriteLine($"{name}: rim {a}  surface {b}");
                    if (Math.Abs(a.Top - b.Top) > .6 || Math.Abs(a.Bottom - b.Bottom) > .6 || Math.Abs(a.Left - b.Left) > .6 || Math.Abs(a.Right - b.Right) > .6)
                        throw new Exception($"The focus rim does not trace the row: rim {a}, surface {b}");
                    Shot(editor, name);
                    surface.AnimateState(false, false, false);
                }
            }
            // Favorites by dragging, as people do: into an empty Favorites (it shows while a page is
            // carried), onto a favourite, and a favourite carried back out. The page never moves.
            {
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var model = tree.Navigator!;
                var apply = typeof(Scriblucent.Controls.NotePagesView).GetMethod("ApplyDrop", BindingFlags.Instance | BindingFlags.NonPublic)!;
                PageNavigatorModel.Row Find(Func<PageNavigatorModel.Row, bool> match) => model.Rows.First(match);
                var gen = vm.Notes.Single(n => n.Document.Title == "Genetics").Document;
                var examPlan = vm.Notes.Single(n => n.Document.Title == "Exam plan").Document;
                var parentBefore = gen.ParentNoteId; var groupBefore = gen.GroupId;
                model.ShowsFavoritesDropZone = true; model.Refresh(); Pump(300);
                if (!model.Rows[0].IsFavoritesHeader) throw new Exception("An empty Favorites does not show itself while a page is carried.");
                apply.Invoke(tree, [gen.Id, false, Find(r => r.IsFavoritesHeader), 10.0, 32.0]);
                model.ShowsFavoritesDropZone = false; Pump(600);
                if (!gen.IsPinned) throw new Exception("A page dropped on Favorites did not become a favourite.");
                // Over Favorites the sign is a line where the page will go, never a frame round a row.
                var dropFor = typeof(Scriblucent.Controls.NotePagesView).GetMethod("DropFor", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Thickness Rim(Guid id, bool fromFavorites, PageNavigatorModel.Row row, double y) { var plan = dropFor.Invoke(tree, [id, fromFavorites, row, y, 32.0])!; return (Thickness)plan.GetType().GetProperty("Rim")!.GetValue(plan)!; }
                var underHeader = Rim(examPlan.Id, false, Find(r => r.IsFavoritesHeader), 16);
                var aboveFavorite = Rim(examPlan.Id, false, Find(r => r.IsFavorite && r.Page.Id == gen.Id), 6);
                var belowFavorite = Rim(examPlan.Id, false, Find(r => r.IsFavorite && r.Page.Id == gen.Id), 26);
                Console.WriteLine($"favorites drop sign: header {underHeader}, upper half {aboveFavorite}, lower half {belowFavorite}");
                if (underHeader != new Thickness(0, 0, 0, 2) || aboveFavorite != new Thickness(0, 2, 0, 0) || belowFavorite != new Thickness(0, 0, 0, 2))
                    throw new Exception("The sign over Favorites is not a line where the page will go.");
                apply.Invoke(tree, [examPlan.Id, false, Find(r => r.IsFavorite && r.Page.Id == gen.Id), 26.0, 32.0]); Pump(600);
                if (!examPlan.IsPinned || examPlan.ParentNoteId is not null) throw new Exception("A page dropped on a favourite was not made a favourite (or was nested).");
                string Order() => string.Join(", ", model.Rows.Where(r => r.IsFavorite).Select(r => r.Title));
                if (Order() != "Genetics, Exam plan") throw new Exception("A page dropped below a favourite did not land below it: " + Order());
                // A favourite carried above another moves there.
                apply.Invoke(tree, [examPlan.Id, true, Find(r => r.IsFavorite && r.Page.Id == gen.Id), 6.0, 32.0]); Pump(600);
                if (Order() != "Exam plan, Genetics") throw new Exception("Reordering Favorites by dragging failed: " + Order());
                Console.WriteLine("favorites order after the drops: " + Order());
                apply.Invoke(tree, [gen.Id, true, Find(r => !r.IsGroup && !r.IsFavorite && r.Title == "Cell biology"), 16.0, 32.0]); Pump(600);
                if (gen.IsPinned || gen.ParentNoteId != parentBefore || gen.GroupId != groupBefore) throw new Exception("A favourite carried out of Favorites did not leave it (or the page moved).");
                if (examPlan.IsPinned) vm.Notes.Single(n => n.Document.Id == examPlan.Id).TogglePinCommand.Execute(null); Pump(600);
                Console.WriteLine("favorites drag: into empty Favorites, onto a favourite and back out, pages left in place");
            }
            // Favorites: two pages pinned lead the panel, each also in its place in the tree.
            {
                var favorites = new[] { "Organelles", "Exam plan" }.Select(t => vm.Notes.Single(n => n.Document.Title == t)).ToList();
                foreach (var card in favorites) card.TogglePinCommand.Execute(null);
                Pump(900);
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var rows = ((System.Windows.Controls.ListBox)tree.FindName("Rows")).Items.Cast<PageNavigatorModel.Row>().ToList();
                Console.WriteLine("favorites: " + string.Join(", ", rows.Take(4).Select(r => (r.IsFavoritesHeader ? "[header] " : r.IsFavorite ? "[fav] " : "") + r.Title)));
                if (!rows[0].IsFavoritesHeader || !rows[1].IsFavorite || !rows[2].IsFavorite || !rows[3].IsGroup || !rows[3].SeparatorBefore)
                    throw new Exception("Favorites do not lead the pages panel, set apart from the groups.");
                Shot(editor, "favorites");
                // The sign while a page is carried below the first favourite: a line in the gap.
                {
                    var list = (System.Windows.Controls.ListBox)tree.FindName("Rows");
                    var first = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(rows[1]);
                    var line = (System.Windows.Controls.Border)first.Template.FindName("DropLine", first);
                    line.VerticalAlignment = VerticalAlignment.Bottom; line.Margin = new Thickness(10, 0, 10, -6); line.Visibility = Visibility.Visible;
                    Pump(300); Shot(editor, "favorites-drop");
                    line.Visibility = Visibility.Collapsed;
                }
                foreach (var card in favorites) card.TogglePinCommand.Execute(null);
                Pump(600);
            }
            var mitochondria = notes.Single(n => n.Title == "Mitochondria");
            window.EditorWorkspace.OpenNote(vm.Notes.Single(n => n.Document.Id == mitochondria.Id)); Pump(2000);
            Shot(editor, "breadcrumb");
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var dialog = Application.Current.Windows.OfType<Scriblucent.Views.NotePagePickerDialog>().FirstOrDefault();
                if (dialog is null) return;
                Shot(dialog, "move");
                dialog.Close();
            };
            timer.Start();
            Scriblucent.Controls.NotePagesView.ShowMovePicker(vm, mitochondria.Id, editor);

            // "Move to…" as people reach it: the row's ⋯ menu, then the item. Frames are recorded
            // while the dialog arrives, to see whether it shows, vanishes and shows again.
            if (Environment.GetCommandLineArgs().Contains("--frames"))
            {
                var tree = (Scriblucent.Controls.NotePagesView)editor.FindName("PagesTree");
                var list = (System.Windows.Controls.ListBox)tree.FindName("Rows");
                var row = list.Items.Cast<PageNavigatorModel.Row>().First(r => r.Page.Id == mitochondria.Id);
                list.ScrollIntoView(row); Pump(200);
                var item = (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                var rowButton = Scriblucent.Controls.CollectionSelectionFrame.Descendants(item).OfType<System.Windows.Controls.Button>().First(b => b.Name == "RowButton");
                typeof(Scriblucent.Controls.NotePagesView).GetMethod("ShowRowDetails", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, [rowButton, true, false]);
                var more = Scriblucent.Controls.CollectionSelectionFrame.Descendants(rowButton).OfType<System.Windows.Controls.Button>().First(b => b.Name != "Chevron" && b != rowButton);
                typeof(Scriblucent.Controls.NotePagesView).GetMethod("RowMore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, [more, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
                Pump(500);
                var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).OfType<System.Windows.Media.Visual>()
                    .SelectMany(v => Scriblucent.Controls.CollectionSelectionFrame.Descendants(v).OfType<System.Windows.Controls.ContextMenu>()).First(m => m.IsOpen);
                var moveItem = menu.Items.OfType<System.Windows.Controls.MenuItem>().First(m => (string)m.Header == LocalizationService.GetString("MoveTo"));
                NoteMotionNative.GetWindowRect(new WindowInteropHelper(editor).Handle, out var area);
                
                // A few screen pixels sampled every few milliseconds on a thread of their own, so
                // no flash between frames goes unseen: the dialog's middle, the pages, the note.
                var points = new[] { (Name: "dialog", X: (area.Left + area.Right) / 2, Y: (area.Top + area.Bottom) / 2),
                    (Name: "pages", X: area.Left + 90, Y: area.Top + 300), (Name: "note", X: area.Right - 200, Y: area.Bottom - 200) };
                var samples = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var sampling = true; var started = System.Diagnostics.Stopwatch.StartNew();
                var sampler = new System.Threading.Thread(() =>
                {
                    var dc = PagesLookGetDC(IntPtr.Zero);
                    string last = "";
                    while (Volatile.Read(ref sampling))
                    {
                        var line = string.Join(" ", points.Select(p => { var c = PagesLookGetPixel(dc, p.X, p.Y); return $"{p.Name}={((c & 0xFF) + ((c >> 8) & 0xFF) + ((c >> 16) & 0xFF)) / 3,3}"; }));
                        if (line != last) { samples.Enqueue($"{started.ElapsedMilliseconds,5} ms  {line}"); last = line; }
                        System.Threading.Thread.Sleep(2);
                    }
                    PagesLookReleaseDC(IntPtr.Zero, dc);
                }) { IsBackground = true };
                sampler.Start();
                var recorder = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
                recorder.Tick += (_, _) =>
                {
                    recorder.Stop(); Volatile.Write(ref sampling, false);
                    Application.Current.Windows.OfType<Scriblucent.Views.NotePagePickerDialog>().FirstOrDefault()?.Close();
                };
                recorder.Start();
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.MenuItemAutomationPeer(moveItem)).Invoke();
                Pump(1500);
                sampler.Join(500);
                Console.WriteLine("screen changes after the menu item (" + theme + "):");
                foreach (var sample in samples) Console.WriteLine("  " + sample);

                // The same measurement for another of the app's dialogs over this window (rename).
                samples.Clear(); sampling = true; started.Restart();
                var renameSampler = new System.Threading.Thread(() =>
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
                renameSampler.Start();
                var rename = new Scriblucent.Views.SimpleInputDialog("Rename", "Rename", "Mitochondria") { Owner = editor };
                var closer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
                closer.Tick += (_, _) => { closer.Stop(); Volatile.Write(ref sampling, false); rename.Close(); };
                closer.Start(); rename.ShowDialog(); renameSampler.Join(500);
                Console.WriteLine("screen changes for the rename dialog (" + theme + "):");
                foreach (var sample in samples) Console.WriteLine("  " + sample);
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
    }
}
