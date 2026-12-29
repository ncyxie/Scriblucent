using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// A note carried into a group with the real mouse, through the system's own drag: --drag-by-hand [--dark].
    /// Takes the mouse for three seconds, so on the real screen only. Leaves a picture of each step.
    /// </summary>
    private static void ProbeDragByHand()
    {
        var store = Path.Combine(_output, "drag-store"); Directory.CreateDirectory(store);
        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = new AppSettings { Theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light", LastView = "Notes", EnableAiFeatures = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        var group = new LibraryGroupData { GroupId = Guid.NewGuid(), Name = "Biology" };
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = [.. Enumerable.Range(0, 7).Select(i => new NoteDocument { Title = $"Note {i}", Content = "A few words.", SearchablePreview = "A few words.", GroupId = i < 3 ? group.GroupId : null })],
            Groups = [group]
        }));
        LoadNativeControlResources(settings.Theme); MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = 1200, Height = 860, Left = 60, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = window; var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        GetCursorPos(out var previous);
        try
        {
            window.Show(); NoteMotionNative.BringToForeground(window);
            var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(1000);
            LibraryCard Card(string title) => ControlTree(window).OfType<LibraryCard>().First(card => card.IsVisible && (card.DataContext as NoteCardViewModel)?.Title == title);
            Point Middle(FrameworkElement on) => on.PointToScreen(new Point(on.ActualWidth / 2, on.ActualHeight / 2));
            var note = vm.Notes.Items.First(n => n.Title == "Note 5"); var from = Middle(Card("Note 5")); var to = Middle(Card("Note 1"));
            void Shot(string name)
            {
                var r = window.Dispatcher.Invoke(() => { NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var rect); return rect; });
                NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"drag-{name}-{settings.Theme.ToLowerInvariant()}.png"));
            }
            var done = false; Exception? wrong = null;
            // The system's drag holds the window's thread, so the hand is another one.
            var hand = new Thread(() =>
            {
                try
                {
                    SetCursorPos((int)from.X, (int)from.Y); Thread.Sleep(250); Shot("1-over");
                    mouse_event(2, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(80);
                    for (var i = 1; i <= 60; i++)
                    {
                        SetCursorPos((int)(from.X + (to.X - from.X) * i / 60), (int)(from.Y + (to.Y - from.Y) * i / 60)); Thread.Sleep(10);
                        if (i == 30) Shot("2-carried");
                    }
                    Thread.Sleep(500); Shot("3-over-the-group");
                    mouse_event(4, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(120); Shot("4-dropped"); Thread.Sleep(900); Shot("5-settled");
                }
                catch (Exception error) { wrong = error; }
                finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); done = true; }
            });
            hand.Start(); while (!done) Pump(20); Pump(300);
            if (wrong is not null) throw wrong;
            Require(note.Document.GroupId == group.GroupId, "The note did not land in the group it was dropped on.");
            Require(_app.Windows.Count == 1, "The carried picture stayed after the drop.");
            Require(ControlTree(window).OfType<LibraryCard>().Where(card => card.IsVisible).All(card => card.Opacity > .99), "A card stayed dimmed.");
            Console.WriteLine($"PASS {settings.Theme}: carried by hand into the group, {vm.Notes.Items.Count(n => n.Document.GroupId == group.GroupId)} notes in it, nothing left behind");
        }
        finally { SetCursorPos(previous.X, previous.Y); CloseLoadingWindow(window); }
    }
}
