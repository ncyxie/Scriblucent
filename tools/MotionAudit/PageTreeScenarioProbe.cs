using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Controls.PageTree;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// The new pages tree used as a person uses it, with real (posted) input on a small library:
    /// hover, fold, open, open behind, choose a range, keys, rename in place, every kind of drop,
    /// auto-unfold, cancel, undo, the menu and the icon card, search. Each step checks what came
    /// of it (rows, tabs, the library) and leaves a picture. `--dark` for the dark theme.
    /// </summary>
    private static void ProbePageTreeScenarios()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var store = Path.Combine(_output, "scenario-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var exams = Guid.NewGuid();
        var notes = new List<NoteDocument>();
        NoteDocument Page(string title, NoteDocument? parent = null, Guid? group = null)
        {
            var note = new NoteDocument { Title = title, ParentNoteId = parent?.Id, GroupId = parent?.GroupId ?? group, Content = "<p>A few lines.</p>" };
            notes.Add(note); return note;
        }
        var cell = Page("Cell biology", group: biology);
        var organelles = Page("Organelles", cell); Page("Mitochondria", organelles); Page("Ribosomes", organelles);
        var membranes = Page("Membranes", cell);
        var genetics = Page("Genetics", group: biology); var mendel = Page("Mendel's laws", genetics);
        var plan = Page("Exam plan", group: exams); Page("Week 1", plan); Page("Week 2", plan);
        var reading = Page("Reading list"); var journal = Page("Journal"); Page("November", journal); var ideas = Page("Ideas");
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = notes,
            Groups = [new NoteGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0, BackgroundColor = "#FF4F8A6B" },
                      new NoteGroupData { GroupId = exams, Name = "Exam prep", NameVersion = 1, SortOrder = 1 }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = false };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 900, Height = 700, Left = 700, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var failures = new List<string>();
        void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures.Add(what); }

        main.Show();
        var loading = (FrameworkElement)main.FindName("DashboardLoadingLayer");
        WaitLoading(() => vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(800);
        vm.SelectedSortOptionKey = "title-asc"; Pump(300);

        // The tree as the pages panel holds it: 272 wide, the sidebar's fill, its 8 padding.
        var tree = new PageTreeView { DataContext = vm };
        var host = new Window
        {
            Width = 288, Height = 760, Left = 20, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Content = new Border { Padding = new Thickness(8), Child = tree }, ShowInTaskbar = false,
        };
        ((Border)host.Content).SetResourceReference(Border.BackgroundProperty, "SidebarBackground");
        host.Show(); Pump(900);
        var list = (ListBox)tree.FindName("List");
        var model = tree.Model!;
        var input = new PostedInput(Pump);
        var shots = 0;
        void Shot(string name)
        {
            NoteMotionNative.BringToForeground(host); Pump(450);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(host).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"tree-{++shots:D2}-{name}-{theme.ToLowerInvariant()}.png"));
        }
        string Shape() => string.Join(" | ", model.Rows.Select(r => r.Kind switch
        {
            PageRowKind.FavoritesHeader or PageRowKind.Group => "#" + r.Title + (r.Expanded ? "" : "+"),
            PageRowKind.Favorite => "*" + r.Title,
            PageRowKind.Empty => new string('.', r.Depth) + "(empty)",
            _ => new string('.', r.Depth) + r.Title + (r.ChildCount > 0 && !r.Expanded ? "+" : ""),
        }));
        PageRow Row(string title, PageRowKind kind = PageRowKind.Page) => model.Rows.First(r => r.Kind == kind && r.Title == title);
        FrameworkElement Face(PageRow row)
        {
            list.ScrollIntoView(row); list.UpdateLayout();
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            var body = (ContentPresenter)item.Template.FindName("Body", item);
            return (FrameworkElement)VisualTreeHelper.GetChild(body, 0);
        }
        // A point on a row: x from its left (negative: from its right), y as a fraction of its height.
        Point At(PageRow row, double x = 120, double fy = .5)
        {
            var face = Face(row);
            return face.TranslatePoint(new Point(x < 0 ? face.ActualWidth + x : x, face.ActualHeight * fy), list);
        }
        FrameworkElement Part(PageRow row, string name)
        {
            Face(row);
            return CollectionSelectionFrame.Descendants(Face(row)).OfType<FrameworkElement>().First(e => e.Name == name);
        }
        T Template<T>(string name) where T : class => (T)list.Template.FindName(name, list);
        int Tabs() => main.EditorWorkspace.Window is { } editor ? ((TabControl)editor.FindName("EditorTabs")).Items.Count : 0;
        string FrontTab() => main.EditorWorkspace.Window is { } editor && ((TabControl)editor.FindName("EditorTabs")).SelectedItem is TabItem { ToolTip: string tip } ? tip : "";
        bool Visible(FrameworkElement element) => element.Visibility == Visibility.Visible && element.IsVisible;
        Button? HoverFace() => new[] { Template<Button>("FaceA"), Template<Button>("FaceB") }.FirstOrDefault(f => f.Visibility == Visibility.Visible);
        void KeepEditorAside() { if (main.EditorWorkspace.Window is { } editor && editor.Left < 400) { editor.Left = 700; editor.Top = 60; editor.Width = 900; editor.Height = 650; } Pump(200); }

        try
        {
            Console.WriteLine("Rows:");
            Check(Shape() == "#Biology | Cell biology+ | Genetics+ | #Exam prep | Exam plan+ | #Ungrouped | Ideas | Journal+ | Reading list",
                "the tree lists sections in order, pages by title, folded counts (" + Shape() + ")");
            Shot("rest");

            Console.WriteLine("Hover:");
            input.Move(list, At(Row("Cell biology")), steps: 4); Pump(400);
            var face = HoverFace();
            var faceTop = face is null ? double.NaN : Canvas.GetTop(face);
            var rowTop = Face(Row("Cell biology")).TranslatePoint(new Point(), Template<Canvas>("Under")).Y;
            Check(face is not null && Math.Abs(faceTop - rowTop) < 1, $"a hovered row shows the sidebar's face over it (face top {faceTop:0.#}, row top {rowTop:0.#})");
            var icon = Part(Row("Cell biology"), "Icon");
            Check(icon.Opacity < .1, $"its icon gives way to the fold chevron (icon opacity {icon.Opacity:0.##})");
            Shot("hover");
            input.Move(list, At(Row("Genetics")), steps: 3); Pump(400);
            Check(icon.Opacity > .6, $"leaving, the icon comes back ({icon.Opacity:0.##})");

            Console.WriteLine("Fold:");
            input.Move(list, At(Row("Cell biology"), 24), steps: 3); Pump(250);
            input.Click(list, At(Row("Cell biology"), 24), 500);
            Check(Row("Cell biology").Expanded && model.Rows.Any(r => r.Title == "Organelles"), "the chevron unfolds a page (" + Shape() + ")");
            Check(Tabs() == 0, "the chevron does not open the page");
            input.Move(list, At(Row("Membranes"), 16 + 24), steps: 3); Pump(250);
            input.Click(list, At(Row("Membranes"), 16 + 24), 500);
            Check(model.Rows.Any(r => r.Kind == PageRowKind.Empty && r.Id == membranes.Id), "an unfolded page without subpages says so (" + Shape() + ")");
            input.Move(list, new Point(140, list.ActualHeight - 20), steps: 3); Pump(400);
            Shot("unfolded");
            input.Click(list, At(Row("Membranes"), 16 + 24), 400);
            Check(!model.Rows.Any(r => r.Kind == PageRowKind.Empty), "folded again, the line goes");

            Console.WriteLine("Open:");
            Guid? opened = null; tree.PageOpened += id => opened = id;
            input.Click(list, At(Row("Genetics")), 1500); KeepEditorAside();
            Check(Tabs() == 1 && FrontTab() == "Genetics" && opened == genetics.Id, $"a click opens the page in its tab (tabs {Tabs()}, front '{FrontTab()}')");
            Check(Row("Genetics").IsCurrent, "its row shows it is open");
            Shot("open");
            input.Modifiers = ModifierKeys.Control;
            input.Click(list, At(Row("Exam plan")), 1200);
            input.Modifiers = ModifierKeys.None;
            Check(Tabs() == 2 && FrontTab() == "Genetics", $"Ctrl+click opens a tab behind (tabs {Tabs()}, front '{FrontTab()}')");
            input.MiddleClick(list, At(Row("Ideas")), 1200);
            Check(Tabs() == 3 && FrontTab() == "Genetics", $"a middle click opens a tab behind (tabs {Tabs()}, front '{FrontTab()}')");
            Check(Row("Genetics").IsCurrent && !Row("Ideas").IsCurrent, "the open page stays the one in front");
            // Hovered and left, a row's own parts come back as they were: the open page's icon at
            // full strength, a folded section's chevron still showing.
            input.Move(list, At(Row("Genetics")), steps: 3); Pump(400);
            input.Move(list, At(Row("Reading list")), steps: 3); Pump(600);
            var openIcon = Part(Row("Genetics"), "Icon").Opacity;
            Check(openIcon > .95, $"hovered and left, the open page's icon is back at full strength ({openIcon:0.##})");
            input.Click(list, At(Row("Exam prep", PageRowKind.Group)), 500);
            input.Move(list, At(Row("Exam prep", PageRowKind.Group)), steps: 3); Pump(400);
            input.Move(list, At(Row("Reading list")), steps: 3); Pump(600);
            var folded = Part(Row("Exam prep", PageRowKind.Group), "Chevron").Opacity;
            Check(!Row("Exam prep", PageRowKind.Group).Expanded && folded > .95, $"hovered and left, a folded section's chevron still shows ({folded:0.##})");
            input.Click(list, At(Row("Exam prep", PageRowKind.Group)), 500);
            Check(Row("Exam prep", PageRowKind.Group).Expanded, "a click on the section unfolds it again");

            Console.WriteLine("Choose:");
            input.Modifiers = ModifierKeys.Shift;
            input.Click(list, At(Row("Ideas")), 500);
            input.Modifiers = ModifierKeys.None;
            var chosen = model.Selected.Select(id => vm.FindNoteById(id)!.Document.Title).Order().ToList();
            Check(model.IsSelecting && chosen.SequenceEqual(["Exam plan", "Genetics", "Ideas"]), "Shift+click chooses the range from the open page (" + string.Join(", ", chosen) + ")");
            Check(PageTreeView.GetIsChoosing(list), "rows show their checkboxes");
            Shot("choosing");
            input.Click(list, At(Row("Exam plan")), 400);
            Check(!model.Selected.Contains(plan.Id), "while choosing a click toggles a page");
            input.Key(list, Key.Escape, 300);
            Check(!model.IsSelecting && model.Selected.Count == 0, "Escape stops choosing");

            Console.WriteLine("Keys:");
            input.Key(list, Key.Home, 300);
            var rim = Template<Border>("KeyRim");
            Check(Visible(rim), "keys show their rim");
            input.Key(list, Key.Down, 250);
            Check(Math.Abs(Canvas.GetTop(rim) - Face(Row("Cell biology")).TranslatePoint(new Point(), Template<Canvas>("Over")).Y) < 1, "Down moves it a row");
            input.Key(list, Key.Left, 400);
            Check(!Row("Cell biology").Expanded, "Left folds");
            input.Key(list, Key.Right, 400);
            Check(Row("Cell biology").Expanded, "Right unfolds");
            input.Key(list, Key.Right, 400);
            Check(Math.Abs(Canvas.GetTop(rim) - Face(Row("Membranes")).TranslatePoint(new Point(), Template<Canvas>("Over")).Y) < 1, "Right again steps into the first subpage");
            input.Key(list, Key.Down, 250);
            Check(Math.Abs(Canvas.GetTop(rim) - Face(Row("Organelles")).TranslatePoint(new Point(), Template<Canvas>("Over")).Y) < 1, "Down goes on to the next");
            Shot("keys");
            input.Key(list, Key.Enter, 1500); KeepEditorAside();
            Check(FrontTab() == "Organelles" && Row("Organelles").IsCurrent, $"Enter opens it (front '{FrontTab()}')");

            Console.WriteLine("Rename:");
            Keyboard.Focus(list); input.Key(list, Key.F2, 400);
            var box = Template<Canvas>("Over").Children.OfType<Border>().Select(b => b.Child).OfType<TextBox>().FirstOrDefault();
            Check(box is { IsKeyboardFocusWithin: true } && box.SelectionLength == "Organelles".Length, "F2 puts a field over the title, all chosen");
            if (box is not null)
            {
                input.Type(box, "Organelles of the cell", 30); Shot("rename");
                input.Key(box, Key.Enter, 500);
            }
            Check(vm.FindNoteById(organelles.Id)!.Document.Title == "Organelles of the cell" && model.Rows.Any(r => r.Title == "Organelles of the cell"), "Enter renames the page");
            input.Key(list, Key.F2, 400);
            box = Template<Canvas>("Over").Children.OfType<Border>().Select(b => b.Child).OfType<TextBox>().FirstOrDefault();
            if (box is not null) { input.Type(box, "Nope", 30); input.Key(box, Key.Escape, 400); }
            Check(vm.FindNoteById(organelles.Id)!.Document.Title == "Organelles of the cell", "Escape leaves the title as it was");

            Console.WriteLine("Drops:");
            var cbefore = Shape();
            input.Drag(list, At(Row("Ideas")), At(Row("Genetics"), 140, .5), steps: 14, settle: 30, beforeRelease: () =>
            {
                Pump(250);
                var tint = HoverFace();
                Check(tint is not null && Math.Abs(Canvas.GetTop(tint) - Face(Row("Genetics")).TranslatePoint(new Point(), Template<Canvas>("Under")).Y) < 1 && !Visible(Template<Border>("DropLine")),
                    "over a page's middle: its row tints, no line");
                Shot("drop-into");
            });
            Pump(500);
            Check(vm.FindNoteById(ideas.Id)!.Document.ParentNoteId == genetics.Id, "dropped there it becomes a subpage (" + Shape() + ")");
            Check(Row("Genetics").Expanded, "and its new parent unfolds");

            input.Drag(list, At(Row("Reading list")), At(Row("Exam plan"), 140, .12), steps: 14, settle: 30, beforeRelease: () =>
            {
                Pump(250);
                var line = Template<Border>("DropLine");
                var top = Face(Row("Exam plan")).TranslatePoint(new Point(), Template<Canvas>("Over")).Y;
                Check(Visible(line) && Canvas.GetTop(line) < top && Canvas.GetTop(line) > top - 10, $"over its top third: a line in the gap above (line {Canvas.GetTop(line):0.#}, row {top:0.#})");
                Shot("drop-line");
            });
            Pump(500);
            var readingDoc = vm.FindNoteById(reading.Id)!.Document;
            var examRoots = model.Rows.SkipWhile(r => r.Title != "Exam prep").Skip(1).TakeWhile(r => !r.IsHeader).Where(r => r.Depth == 0).Select(r => r.Title).ToList();
            Check(readingDoc.GroupId == exams && readingDoc.ParentNoteId is null && examRoots.Take(2).SequenceEqual(["Reading list", "Exam plan"]),
                "dropped there it goes before that page, in its group (" + string.Join(", ", examRoots) + ")");
            Check(vm.SelectedSortOptionKey == "manual", $"a reorder sets the order to manual ({vm.SelectedSortOptionKey})");
            Keyboard.Focus(list);
            input.Modifiers = ModifierKeys.Control; input.Key(list, Key.Z, 600); input.Modifiers = ModifierKeys.None;
            readingDoc = vm.FindNoteById(reading.Id)!.Document;
            Check(readingDoc.GroupId is null && vm.SelectedSortOptionKey == "title-asc", $"Ctrl+Z puts it back, sort and all (group {readingDoc.GroupId}, sort {vm.SelectedSortOptionKey})");

            // To Favorites: carried to the top, the section shows itself to take it (not before:
            // the rows under the pointer stay where they are).
            input.Move(list, At(Row("Journal")), steps: 2); input.Down(); input.Move(list, At(Row("Journal"), 140, .9), steps: 3, settle: 60); Pump(300);
            Check(model.Rows.FirstOrDefault()?.Kind == PageRowKind.Group, "carrying a page does not move the rows under it");
            input.Move(list, new Point(140, 10), steps: 12, settle: 30); Pump(300);
            Check(model.Rows.FirstOrDefault()?.Kind == PageRowKind.FavoritesHeader, "carried to the top, Favorites shows itself to take it");
            input.Move(list, At(Row("Favorites", PageRowKind.FavoritesHeader)), steps: 10, settle: 30); Pump(250);
            Check(Visible(Template<Border>("DropLine")), "over Favorites: a line under it");
            Shot("drop-favorite");
            input.Up(); Pump(600);
            Check(vm.FindNoteById(journal.Id)!.Document.IsPinned && model.Rows.Any(r => r.Kind == PageRowKind.Favorite && r.Title == "Journal"), "dropped there it is a favourite (" + Shape() + ")");
            Check(model.Rows.Any(r => r.Kind == PageRowKind.Page && r.Title == "Journal"), "and stays in its place in the tree");
            // Carried there again, it says it is there already, and its row there lights.
            input.Move(list, At(Row("Journal")), steps: 2); input.Down(); input.Move(list, At(Row("Journal"), 140, .9), steps: 3, settle: 60);
            input.Move(list, At(Row("Favorites", PageRowKind.FavoritesHeader)), steps: 12, settle: 30); Pump(300);
            var already = ControlTree(tree).OfType<TextBlock>().FirstOrDefault(t => t.Name == "AlreadyFavorite");
            Check(already is { IsVisible: true } && already.Text == LocalizationService.GetString("PageAlreadyFavorite"), $"carried to Favorites again, it says it is in Favorites already ('{already?.Text}', shown {already?.IsVisible})");
            Shot("drop-already-favorite");
            input.Move(list, At(Row("Genetics"), 140, .5), steps: 8, settle: 30); Pump(200);
            Check(already is { IsVisible: false }, "carried away from Favorites, it no longer says so");
            input.Key(list, Key.Escape, 300); input.Up(); Pump(400);
            input.Drag(list, At(Row("Journal", PageRowKind.Favorite)), At(Row("Genetics"), 140, .5), steps: 14, settle: 30);
            Pump(600);
            Check(!vm.FindNoteById(journal.Id)!.Document.IsPinned && vm.FindNoteById(journal.Id)!.Document.ParentNoteId is null, "a favourite carried out is no longer one, and does not move");
            Check(model.Rows.All(r => r.Kind is not (PageRowKind.FavoritesHeader or PageRowKind.Favorite)), "Favorites, empty, goes (" + Shape() + ")");

            // Held over a folded page, it unfolds; Escape puts everything back.
            input.Move(list, At(Row("Membranes")), steps: 2); input.Down(); input.Move(list, At(Row("Membranes"), 140, .9), steps: 3, settle: 40);
            input.Move(list, At(Row("Exam plan"), 140, .5), steps: 12, settle: 30); Pump(900);
            Check(Row("Exam plan").Expanded, "held over a folded page, it unfolds");
            Shot("auto-unfold");
            input.Key(list, Key.Escape, 300); input.Up(); Pump(400);
            Check(vm.FindNoteById(membranes.Id)!.Document.ParentNoteId == cell.Id && model.Rows.All(r => r.Kind != PageRowKind.FavoritesHeader), "Escape cancels the carry");
            input.Drag(list, At(Row("Cell biology")), At(Row("Membranes"), 140, .5), steps: 14, settle: 30); Pump(400);
            Check(vm.FindNoteById(cell.Id)!.Document.ParentNoteId is null, "a page cannot go into its own subpage");

            Console.WriteLine("Menu:");
            input.RightClick(list, At(Row("Genetics")), 500);
            var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            Check(menu is not null && menu.Items.OfType<MenuItem>().Select(i => i.Header as string).SequenceEqual(
                ["Open", "Open in new tab", "New subpage", "Add to favorites", "Copy link", "Icon…", "Rename", "Move to…", "Remove from group", "Duplicate",
                    "Export with subpages…", "Info", "Schedule in calendar…", "Select items", "Delete"]),
                "a right click opens the page's menu (" + string.Join(", ", menu?.Items.OfType<MenuItem>().Select(i => i.Header) ?? []) + ")");
            Shot("menu");
            if (menu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == "Icon…") is { } iconItem)
            {
                input.Move(iconItem, new Point(30, 10)); Pump(120); input.Click(iconItem, new Point(30, 10), 600);
            }
            var star = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<Button>().FirstOrDefault(b => b.ToolTip as string == "Star" && b.IsVisible);
            Check(star is not null, "Icon… opens a card of icons");
            if (star is not null) { Shot("icons"); input.Move(star, new Point(16, 16)); Pump(120); input.Click(star, new Point(16, 16), 500); }
            Check(vm.FindNoteById(genetics.Id)!.Document.Icon == "Star" && Row("Genetics").Icon == "Star", "choosing one gives the page that icon");

            // Duplicate, then Ctrl+Z: the copy goes, and the icon given just before stays.
            var before = vm.Notes.Count;
            input.RightClick(list, At(Row("Genetics")), 500);
            var again = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            if (again?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == "Duplicate") is { } duplicate)
            {
                input.Move(duplicate, new Point(30, 10)); Pump(120); input.Click(duplicate, new Point(30, 10), 600);
            }
            var copies = vm.Notes.Count - before;
            Check(copies > 0 && model.Rows.Any(r => r.Title.StartsWith("Genetics") && r.Title != "Genetics"), $"Duplicate adds a copy beside it ({copies} pages)");
            Keyboard.Focus(list);
            input.Modifiers = ModifierKeys.Control; input.Key(list, Key.Z, 600); input.Modifiers = ModifierKeys.None;
            Check(vm.Notes.Count == before && model.Rows.All(r => !r.Title.StartsWith("Genetics") || r.Title == "Genetics") && vm.FindNoteById(genetics.Id)!.Document.Icon == "Star",
                $"Ctrl+Z takes the copy back, not the icon before it ({vm.Notes.Count - before} extra, icon {vm.FindNoteById(genetics.Id)!.Document.Icon})");

            Console.WriteLine("Tooltips:");
            ToolTip? OpenTip() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ToolTip>().FirstOrDefault(t => t.IsOpen);
            string TipText(ToolTip? tip) => tip is null ? "none" : string.Join(" | ", CollectionSelectionFrame.Descendants(tip).OfType<TextBlock>().Select(b => b.Text));
            string Rest(PageRow row, string? shot = null)
            {
                input.Move(list, At(row), steps: 3); Pump(1500);
                var tip = OpenTip();
                if (shot is not null && tip is not null && PresentationSource.FromVisual(tip) is HwndSource tipSource)
                {
                    // The tooltip is a window of its own: the picture takes it with the tree.
                    NoteMotionNative.GetWindowRect(new WindowInteropHelper(host).Handle, out var h);
                    NoteMotionNative.GetWindowRect(tipSource.Handle, out var t);
                    var left = Math.Min(h.Left, t.Left); var top = Math.Min(h.Top, t.Top);
                    NoteMotionNative.Capture(new Rect(left, top, Math.Max(h.Right, t.Right) - left, Math.Max(h.Bottom, t.Bottom) - top),
                        Path.Combine(_output, $"tree-{++shots:D2}-{shot}-{theme.ToLowerInvariant()}.png"));
                }
                var text = TipText(tip);
                input.Move(list, new Point(140, list.ActualHeight - 10), steps: 2); Pump(400);
                return text;
            }
            const string longTitle = "Organelles of the cell, and how each of them keeps it alive";
            vm.RenamePage(organelles.Id, longTitle); Pump(400);
            input.Move(list, At(Row(longTitle)), steps: 3); Pump(400);
            var longLabel = Part(Row(longTitle), "Title");
            var titleEnd = longLabel.TranslatePoint(new Point(longLabel.ActualWidth, 0), list).X;
            var shownActions = Template<Canvas>("Over").Children.OfType<Grid>().Where(g => g.Visibility == Visibility.Visible)
                .SelectMany(g => CollectionSelectionFrame.Descendants(g)).OfType<StackPanel>().FirstOrDefault(p => p.Orientation == Orientation.Horizontal);
            var actionsStart = shownActions?.TranslatePoint(new Point(), list).X ?? double.NaN;
            Check(titleEnd <= actionsStart + .5, $"hovered, a long title ends before the row's actions (title ends {titleEnd:0.#}, actions start {actionsStart:0.#})");
            var cutTip = Rest(Row(longTitle), "tooltip");
            Check(longLabel.Margin.Right == 0, $"left, the title has its room back (right margin {longLabel.Margin.Right:0.#})");
            Check(cutTip == longTitle + " | Cell biology", $"resting on a title cut short shows it in full, with its place ({cutTip})");
            var shortTip = Rest(Row("Ideas"));
            Check(shortTip == "none", $"a title that fits shows no tooltip ({shortTip})");
            vm.RenamePage(organelles.Id, "Organelles of the cell"); Pump(300);
            vm.SetFavorite(mendel.Id, true); Pump(400);
            var favoriteTip = Rest(Row("Mendel's laws", PageRowKind.Favorite));
            Check(favoriteTip == "Mendel's laws | Genetics", $"a favorite, listed flat, shows its place ({favoriteTip})");
            vm.SetFavorite(mendel.Id, false); Pump(400);
            Check(OpenTip() is null && model.Rows.All(r => r.Kind != PageRowKind.Favorite), "the pointer gone, no tooltip stays");

            Console.WriteLine("Search:");
            tree.Search("mito"); Pump(300);
            Check(Shape() == "#Biology | Cell biology | .Organelles of the cell | ..Mitochondria", "search lists matches with their ancestors (" + Shape() + ")");
            Shot("search");
            tree.Search(""); Pump(300);
            Check(model.Rows.Any(r => r.Title == "Reading list") && Row("Cell biology").Expanded, "clearing it brings the tree back (" + Shape() + ")");
            input.Move(list, new Point(140, list.ActualHeight - 10), steps: 2); Pump(300);
            Shot("end");

            Console.WriteLine("A list that scrolls:");
            host.Height = 300; Pump(600);
            var viewer = Template<ScrollViewer>("Viewer");
            Check(viewer.ScrollableHeight > 0, $"(the list scrolls: {viewer.ScrollableHeight:0} to scroll)");
            input.Move(list, At(Row("Cell biology")), steps: 4, settle: 30); Pump(400);
            var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
            var plate = HoverFace();
            var faceRight = plate is null ? double.NaN : plate.TranslatePoint(new Point(plate.ActualWidth, 0), list).X;
            var barLeft = bar.TranslatePoint(new Point(), list).X;
            Check(plate is not null && faceRight <= barLeft + .5, $"a hovered row ends before the scroll bar (row ends {faceRight:0.#}, bar starts {barLeft:0.#})");
            Shot("scrolling-hover");
            host.Height = 760; Pump(600);

            Console.WriteLine("Menus on the screen:");
            Scriblucent.Behaviors.ContextMenuWorkArea.Register();
            var work = SystemParameters.WorkArea;
            // A menu taller than the screen: held to the work area, it scrolls.
            var tall = new ContextMenu { PlacementTarget = list, Placement = PlacementMode.Bottom };
            for (var n = 1; n <= 80; n++) tall.Items.Add(new MenuItem { Header = $"Item {n}" });
            tall.IsOpen = true; Pump(900);
            var tallTop = tall.PointToScreen(new Point(32, 32)); var tallBottom = tall.PointToScreen(new Point(32, tall.ActualHeight - 32));
            var tallScroller = ControlTree(tall).OfType<ScrollViewer>().FirstOrDefault();
            NoteMotionNative.Capture(new Rect(work.Left, work.Top, work.Width * VisualTreeHelper.GetDpi(list).DpiScaleX, work.Height * VisualTreeHelper.GetDpi(list).DpiScaleY), Path.Combine(_output, "tall-menu.png"));
            Console.WriteLine($"  (tall menu: actual {tall.ActualWidth:0}x{tall.ActualHeight:0}, max {tall.MaxHeight:0}, offset {tall.VerticalOffset:0})");
            var dpiY = VisualTreeHelper.GetDpi(list).DpiScaleY;
            Check(tallTop.Y / dpiY >= work.Top - 1 && tallBottom.Y / dpiY <= work.Bottom + 1 && tallBottom.Y / dpiY - tallTop.Y / dpiY >= work.Height - 40 && tallScroller is { ScrollableHeight: > 0 },
                $"a menu taller than the screen fits it and scrolls (card {tallTop.Y / dpiY:0}–{tallBottom.Y / dpiY:0}, work {work.Top:0}–{work.Bottom:0}, scrolls {tallScroller?.ScrollableHeight:0})");
            // The keys still walk the menu, the highlighted item kept in view, and wrap round.
            var tallItems = tall.Items.OfType<MenuItem>().ToList();
            ((MenuItem)tall.Items[0]).Focus(); Pump(100);
            for (var k = 0; k < 40; k++) input.Key(tall, Key.Down, 20);
            Pump(300);
            var at40 = tallItems.FindIndex(i => i.IsHighlighted);
            var at40Item = at40 >= 0 ? tallItems[at40] : null;
            var at40Bottom = at40Item is null ? double.NaN : at40Item.PointToScreen(new Point(0, at40Item.ActualHeight)).Y / dpiY;
            Check(at40 == 40 && at40Bottom <= work.Bottom + 1, $"Down walks a long menu, keeping the item in view (on item {at40 + 1}, its bottom {at40Bottom:0})");
            tallItems[0].Focus(); Pump(200);
            input.Key(tall, Key.Up, 300);
            var wrapped = tallItems.FindIndex(i => i.IsHighlighted);
            var wrappedBottom = wrapped >= 0 ? tallItems[wrapped].PointToScreen(new Point(0, tallItems[wrapped].ActualHeight)).Y / dpiY : double.NaN;
            Check(wrapped == tallItems.Count - 1 && wrappedBottom <= work.Bottom + 1, $"Up from the first item wraps to the last, scrolled into view (on item {wrapped + 1}, its bottom {wrappedBottom:0})");
            if (tallScroller is not null) { tallScroller.ScrollToEnd(); Pump(200); }
            var last = (MenuItem)tall.Items[^1];
            Check(last.IsVisible && last.PointToScreen(new Point(0, last.ActualHeight)).Y / dpiY <= work.Bottom + 1, "its last item can be scrolled to");
            tall.IsOpen = false; Pump(300);
            // A row's menu asked for at the bottom of the screen stays on it.
            host.Top = work.Bottom - host.Height; Pump(600);
            var lowRow = model.Rows.Last(r => r.IsPage);
            input.RightClick(list, At(lowRow), 900);
            var low = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            if (low is not null)
            {
                var lowBottom = low.PointToScreen(new Point(32, low.ActualHeight - 32)).Y / dpiY;
                var lowScroller = ControlTree(low).OfType<ScrollViewer>().FirstOrDefault();
                var lowItems = low.Items.OfType<MenuItem>().Where(i => i.IsVisible && i.IsEnabled).ToList();
                input.Key(low, Key.Down, 150);
                for (var k = 0; k < lowItems.Count; k++) input.Key(low, Key.Down, 60);
                Pump(200);
                var lowAt = lowItems.FindIndex(i => i.IsHighlighted);
                Check(lowAt == 0, $"a row's menu: Down once per item comes back round to the first ({(lowAt >= 0 ? lowItems[lowAt].Header : "none")})");
                Check(lowBottom <= work.Bottom + 1 && lowScroller is { ScrollableHeight: < .5 },
                    $"a row's menu opened at the bottom of the screen stays on it, whole (ends {lowBottom:0}, work ends {work.Bottom:0}, left to scroll {lowScroller?.ScrollableHeight:0})");
                low.IsOpen = false; Pump(300);
            }
            else Check(false, "a row's menu opened at the bottom of the screen");
            host.Top = 20; Pump(300);
        }
        finally
        {
            Console.WriteLine(failures.Count == 0 ? "All scenarios pass." : $"{failures.Count} failed:\n  " + string.Join("\n  ", failures));
            host.Close();
        }
        if (failures.Count > 0) throw new Exception($"{failures.Count} page tree scenarios failed.");
    }
}
