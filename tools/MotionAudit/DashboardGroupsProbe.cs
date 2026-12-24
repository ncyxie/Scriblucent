using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views.Dashboards;

internal static partial class Program
{
    /// <summary>Four libraries of the same shape: two groups of four, the rest in none.</summary>
    private static void WriteGroupedLibraries(string store, int count)
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        Guid? Group(int i) => i < 4 ? first : i < 8 ? second : null;
        var groups = new[] { new { GroupId = first, Name = "First group", SortOrder = 0 }, new { GroupId = second, Name = "Second group", SortOrder = 1 } };
        void Write<T>(string file, T data) => File.WriteAllText(Path.Combine(store, file), JsonSerializer.Serialize(data));
        Write("notes.json", new { Notes = Enumerable.Range(0, count).Select(i => new NoteDocument { Title = $"Planning {i:D4}", Content = "A short thought.", GroupId = Group(i), LastModified = new DateTime(2026, 1, 1).AddMinutes(i) }).ToList(), Groups = groups });
        Write("flashcard-sets.json", new { Sets = Enumerable.Range(0, count).Select(i => new FlashcardSetDocument { Title = $"Practice {i:D4}", GroupId = Group(i) }).ToList(), Groups = groups });
        Write("mind-maps.json", new { Maps = Enumerable.Range(0, count).Select(i => { var item = NewDocumentDefaults.MindMap(); item.Title = $"Explore {i:D4}"; item.GroupId = Group(i); return item; }).ToList(), Groups = groups });
        Write("quizzes.json", new { Quizzes = Enumerable.Range(0, count).Select(i => new QuizDocument { Title = $"Knowledge {i:D4}", GroupId = Group(i) }).ToList(), Groups = groups });
    }

    /// <summary>The groups, headings and calendar of all four dashboards, in the real window.</summary>
    private static void ProbeDashboardGroups(string theme)
    {
        LoadNativeControlResources(theme);
        var checks = new List<string>();
        var (window, vm, store) = LoadingWindow(theme, MotionPreference.Off, 1);
        WriteGroupedLibraries(store, 40);
        vm.IsRecentSectionVisible = true; vm.IsCalendarSectionVisible = true; vm.IsCalendarSectionExpanded = true; vm.IsCalendarFirst = true;
        try
        {
            window.Show();
            foreach (var kind in Enum.GetValues<EditorDocumentKind>())
            {
                SelectLoadingDashboard(vm, kind); WaitLoading(() => vm.IsActiveDashboardReady && !window.IsDashboardTransitionActive); Pump(400);
                var page = (DashboardPage)window.FindName(vm.ActiveDashboard + "DashboardView");
                var groups = (ItemsControl)page.FindName("GroupsItemsControl"); var where = $"{theme}/{kind}";
                SectionHeading Heading(object group) => ControlTree(groups).OfType<SectionHeading>().Single(heading => ReferenceEquals(heading.DataContext, group));
                void Fits()
                {
                    window.UpdateLayout();
                    foreach (var heading in ControlTree(page).OfType<SectionHeading>().Where(heading => heading.IsVisible))
                    {
                        Require(Math.Abs(heading.ActualHeight - SectionHeadingPanel.RowHeight) < 1, $"{where}: the heading '{heading.Header}' is {heading.ActualHeight:0.#} high.");
                        foreach (var button in ControlTree(heading).OfType<Button>().Where(button => button.IsVisible))
                        {
                            var bounds = button.TransformToAncestor(heading).TransformBounds(new Rect(button.RenderSize));
                            Require(bounds.Left >= -1 && bounds.Right <= heading.ActualWidth + 1, $"{where}: a button leaves the heading '{heading.Header}'.");
                        }
                    }
                }
                Require(groups.Items.Count == 2, $"{where}: {groups.Items.Count} groups show.");
                var group = groups.Items[0]; var name = group.GetType().GetProperty("Name")!;
                Require(Heading(group).ItemCount == 4 && Heading(group).Header as string == "First group", $"{where}: the heading does not tell its group's name and count.");
                Fits(); SaveControlCapture(page, $"page-{kind}-{theme}");
                var before = name.GetValue(group);
                name.SetValue(group, "A deliberately long collection name that must leave every one of its small buttons in its place, however narrow");
                foreach (var width in new[] { 1500d, 900, 640 })
                {
                    window.Width = width; Pump(200); Fits();
                    Require(page.CalendarAtSide == (page.ActualWidth >= 1278 && width > 1400), $"{where}: the calendar stands in the wrong place at {page.ActualWidth:0}.");
                    SaveControlCapture(page, $"page-{kind}-{theme}-{width:0}");
                }
                window.Width = 1280; name.SetValue(group, before); Pump(200);
                Require(!page.CalendarAtSide, $"{where}: the calendar stayed at the side of a narrow page.");
                foreach (var button in ControlTree(page).OfType<SectionHeading>().Where(heading => heading.IsVisible)
                    .Select(heading => ControlTree(heading).OfType<CardActions>().FirstOrDefault()?.Children.OfType<Button>().First()).OfType<Button>().ToArray())
                {
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(200);
                    Require(button.ContextMenu is { IsOpen: true } menu && menu.Items.Count > 0, $"{where}: a heading's menu did not open.");
                    button.ContextMenu!.IsOpen = false; Pump(120);
                }
                ProbeGroupFolding(page, groups, group, where);
                var viewer = (ScrollViewer)page.FindName("DashboardScrollViewer"); var launcher = ControlTree(page).OfType<DashboardCreateMenu>().Single().LauncherButton;
                viewer.ScrollToBottom(); Pump(150);
                var last = ControlTree(page).OfType<FrameworkElement>().Where(card => card.IsVisible && card is CollectionSelectionFrame).Max(card => card.TranslatePoint(new Point(0, card.ActualHeight), page).Y);
                Require(last <= launcher.TranslatePoint(new Point(), page).Y, $"{where}: the last card stays behind the round button.");
                checks.Add($"PASS {where}: headings, long names at three widths, the calendar's place, menus, folding, room for the round button.");
                Console.WriteLine(checks[^1]);
            }
        }
        finally { CloseLoadingWindow(window); }
        File.WriteAllLines(Path.Combine(_output, "group-checks.txt"), checks);
    }

    private static void ProbeGroupFolding(DashboardPage page, ItemsControl groups, object group, string where)
    {
        SectionHeading Heading() => ControlTree(groups).OfType<SectionHeading>().Single(heading => ReferenceEquals(heading.DataContext, group));
        Border Face() => ControlTree(groups).OfType<DashboardGroupCard>().Single(card => ReferenceEquals(card.Tag, group));
        DashboardGroupRevealHost Body() => ControlTree(Face()).OfType<DashboardGroupRevealHost>().Single();
        void Click() => SectionHeading.ToggleExpansionCommand.Execute(null, ControlTree(Heading()).OfType<Button>().First());
        void Settle()
        {
            Pump(40); WaitLoading(() => double.IsNaN(Body().Extent) && !NativeSurfaceMotion.IsRunning(Body(), MotionChannel.Layout)); page.UpdateLayout(); Pump(40);
        }
        foreach (var mode in new[] { MotionPreference.Full, MotionPreference.Reduced, MotionPreference.Off })
        {
            MotionPolicy.Configure(mode, false);
            Click(); Settle();
            Require(!Heading().IsExpanded && Body().Visibility == Visibility.Collapsed && Heading().IsVisible && Heading().ItemCount == 4 && Face().AllowDrop, $"{where}/{mode}: a folded group lost its heading, its count or its place to drop on.");
            Require(Math.Abs(Face().ActualHeight - Heading().ActualHeight) < 1, $"{where}/{mode}: a folded group keeps {Face().ActualHeight - Heading().ActualHeight:0.#} of empty room.");
            Require(ControlTree(groups).OfType<SectionHeading>().Count(heading => heading.IsExpanded) == 1, $"{where}/{mode}: folding one group changed the other.");
            groups.Items.Filter = item => !ReferenceEquals(item, group); Pump(60); groups.Items.Filter = null; Pump(80); page.UpdateLayout();
            Require(!Heading().IsExpanded && Body().Visibility == Visibility.Collapsed, $"{where}/{mode}: searching opened a folded group.");
            MainWindow.ExpandDroppedGroup(group); Settle();
            Require(Heading().IsExpanded && Body() is { Visibility: Visibility.Visible, IsEnabled: true, IsHitTestVisible: true }, $"{where}/{mode}: dropping on a folded group did not open it.");
            for (var i = 0; i < 8; i++) { Click(); Pump(20); }
            Settle();
            Require(Heading().IsExpanded && Body().Visibility == Visibility.Visible && Body().Child.Opacity == 1 && !Body().ClipToBounds, $"{where}/{mode}: quick folding back and forth left the cards hidden, faint or cut.");
        }
        MotionPolicy.Configure(MotionPreference.Off, false);
    }
}
