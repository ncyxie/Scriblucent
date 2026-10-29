using System.IO;
using System.Windows;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Opens the real main window the way the probes host it and leaves it for a person to use,
    /// so the MotionAudit host and Scriblucent.exe can be compared side by side. It works on a
    /// copy of the library (--library-source=, default: the user's library) in the output folder.
    /// </summary>
    private static void ProbeInteractive()
    {
        var source = _rapidAddLibrarySource ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent");
        var store = Path.Combine(_output, "interactive-library");
        Directory.CreateDirectory(store);
        foreach (var file in Directory.GetFiles(source, "*.json"))
            File.Copy(file, Path.Combine(store, Path.GetFileName(file)), overwrite: true);
        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = AppSettingsService.Load();

        var theme = settings.Theme;
        if (!string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) && !string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase))
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            theme = key?.GetValue("AppsUseLightTheme") is int light && light == 0 ? "Dark" : "Light";
        }
        LoadNativeControlResources(theme);
        ThemeManager.SetTheme(theme);
        MotionPolicy.Configure(MotionPreference.Full, false);

        var window = new MainWindow(settings) { Width = 1280, Height = 900 };
        _app.MainWindow = window;
        ((MainViewModel)window.DataContext).PersistenceDirectoryOverride = store;
        Console.WriteLine($"Interactive MotionAudit host: library copy in {store}. Close the window to exit.");
        var frame = new DispatcherFrame();
        window.Closed += (_, _) => frame.Continue = false;
        window.Show(); window.Activate();

        // Replay the sidebar sequence the --sidebar-frames probe runs (8 toggles, no pointer
        // involved), then hand the window over so watching and clicking can be compared.
        var vm = (MainViewModel)window.DataContext;
        var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
        var toggles = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            if (!vm.IsActiveDashboardReady || layer.Visibility != Visibility.Collapsed) return;
            vm.ToggleSidebarCommand.Execute(null);
            if (++toggles >= 8) { timer.Stop(); Console.WriteLine("Sidebar replay done - the window is yours."); }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
