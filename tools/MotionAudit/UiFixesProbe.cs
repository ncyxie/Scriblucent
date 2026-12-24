using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Views;

internal static partial class Program
{
    private static void ProbeUiFixes()
    {
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, new AppSettings { EnableAiFeatures = false });
        var checks = new List<string>();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadNativeControlResources(theme); Scriblucent.ThemeManager.SetTheme(theme); LocalizationService.SetCulture("en");
            // The audit executable is a different entry assembly from the application.
            _app.Resources["BrandLogoSvg"] = new Uri($"pack://application:,,,/Scriblucent;component/Assets/brand-logo-{(theme == "Dark" ? "light" : "dark")}.svg");
            MotionPolicy.Configure(MotionPreference.Full, false);
            Window owner;
            foreach (var key in new[] { "ChromeComboBoxStyle", "InsetComboBoxStyle", "SetSelectorComboBoxStyle" })
            {
                var combo = new ComboBox { Width = 300, ItemsSource = new[] { "A readable choice", "Another choice" }, SelectedIndex = 0,
                    Style = (Style)_app.FindResource(key), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                owner = new Window { Width = 500, Height = 240, Content = combo, ShowInTaskbar = false };
                owner.Show(); owner.UpdateLayout(); Pump(80);
                var hit = combo.InputHitTest(new Point(25, combo.ActualHeight / 2)) as DependencyObject;
                while (hit is not null && hit is not ToggleButton) hit = VisualTreeHelper.GetParent(hit);
                Require(hit is ToggleButton, key + " label does not share its disclosure hit target.");
                var disclosure = (IToggleProvider)new ToggleButtonAutomationPeer((ToggleButton)hit!).GetPattern(PatternInterface.Toggle)!;
                disclosure.Toggle(); Pump(100); Require(combo.IsDropDownOpen, key + " disclosure did not open.");
                disclosure.Toggle(); Pump(80); Require(!combo.IsDropDownOpen, key + " disclosure did not close.");
                if (_pointerControls) WithUiPointer(owner, combo, new Point(25, combo.ActualHeight / 2), () =>
                {
                    mouse_event(2, 0, 0, 0, UIntPtr.Zero); Pump(20); mouse_event(4, 0, 0, 0, UIntPtr.Zero); Pump(100);
                    Require(combo.IsDropDownOpen, key + " only opens from its arrow.");
                    combo.IsDropDownOpen = false; Pump(100);
                });
                owner.Close(); Pump(40);
            }

            var about = new AboutPanel { Visibility = Visibility.Collapsed };
            owner = new Window { Width = 980, Height = 820, Content = about, ShowInTaskbar = false };
            owner.Show(); _app.MainWindow = owner; about.ShowAnimated(); Pump(1000);
            var author = ControlTree(about).OfType<Button>().First(button => button.Tag is string tag && tag.StartsWith("https://github.com/"));
            PointCommand(author, author);
            var face = ControlTree(author).OfType<InteractionSurface>().Single();
            Require(face.CornerRadius == new CornerRadius(10) && face.Padding == new Thickness(8, 7, 8, 7) && face.ActualHeight >= 40,
                "Profile link hover retained compact chip geometry.");
            SaveControlCapture(about, "about-author-hover-" + theme);
            owner.Close(); Pump(100);

            var quiz = new QuizDocument { Title = "Synthetic design check", Questions = [
                new QuizQuestion { Question = "Which answer makes the action clear?", Options = [
                    new QuizOption { Text = "A coordinated material and selection state", IsCorrect = true },
                    new QuizOption { Text = "An unrelated flat canvas fill" } ] },
                new QuizQuestion { Type = QuizQuestionType.PlainText, Question = "Describe a clear visual hierarchy.", PlainTextAnswer = "Clear surfaces" } ] };
            var taking = new QuizTaking(quiz);
            var takingWindow = new Window { Width = 920, Height = 720, ShowInTaskbar = false, Content = taking };
            takingWindow.Show(); Pump(450);
            var flag = (Button)taking.FindName("FlagQuestionButton");
            flag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(240);
            Require(ReferenceEquals(flag.Foreground, taking.FindResource("AccentWarningSubtleForeground")), "The flag did not show it is set.");
            flag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(240);
            Require(ReferenceEquals(flag.Foreground, taking.FindResource("TextColorSecondary")), "The flag did not go quiet again.");
            var option = ControlTree((ItemsControl)taking.FindName("OptionsList")).OfType<Button>().First();
            Require(ReferenceEquals(option.Background, taking.FindResource("InputSurfaceInset")), "An answer lost its face.");
            option.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(240);
            Require(ReferenceEquals(option.Background, taking.FindResource("AccentPrimarySubtleHover")), "A chosen answer did not show it.");
            ((Button)taking.FindName("NextButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(400);
            Require(((TextBox)taking.FindName("OwnWordsBox")).IsVisible, "Plain-text question input was not rendered.");
            taking.Stop(); takingWindow.Close(); Pump(100);

            var card = new Window { Width = 920, Height = 820, ShowInTaskbar = false }; card.Show(); _app.MainWindow = card;
            var flashcard = new EditFlashcardDialog(true) { Owner = card };
            flashcard.Question = "A useful question"; flashcard.Answer = "A clear answer"; flashcard.Show(); Pump(450);
            SaveControlCapture((FrameworkElement)flashcard.Content, "flashcard-fields-" + theme);
            flashcard.Close(); card.Close(); Pump(100);
            checks.Add(theme + ": dropdown hit targets, quiz answers, flashcard fields" +
                (_pointerControls ? "; real selector clicks over label passed." : "; native hit targets and automation disclosure toggles passed; physical pointer checks omitted."));
        }
        Require(typeof(AppSettingsService).GetField("_pendingJson", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) is null,
            "UI fixture queued a user preference write.");
        File.WriteAllLines(Path.Combine(_output, "ui-fixes-checks.txt"), checks);
        foreach (var check in checks) Console.WriteLine(check);
    }

    private static void WithUiPointer(Window window, FrameworkElement target, Point local, Action check)
    {
        var previousWindow = GetForegroundWindow(); GetCursorPos(out var previous);
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            SetForegroundWindow(handle); window.Activate(); Pump(80);
            Require(GetForegroundWindow() == handle, "Native pointer fixture could not activate its window.");
            var screen = target.PointToScreen(local);
            var point = new CursorPoint { X = (int)screen.X, Y = (int)screen.Y };
            Require(WindowFromPoint(point) == handle && SetCursorPos(point.X, point.Y), "Native pointer target is unavailable.");
            Pump(250); check();
        }
        finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); SetCursorPos(previous.X, previous.Y); SetForegroundWindow(previousWindow); }
    }
}
