using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Views;
using Scriblucent.ViewModels;

internal static partial class Program
{
    private static void ProbePaintingWorkspace()
    {
        var foreground = GetForegroundWindow(); GetCursorPos(out var pointer);
        AppSettingsService.SettingsDirectoryOverride = Path.Combine(_output, "preferences");
        var report = new List<string>();
        try
        {
            foreach (var theme in new[] { "Light", "Dark" })
            foreach (var scenario in new[]
            {
                (Language: "en", Mode: MotionPreference.Full, Size: new Size(1050, 820)),
                (Language: "lt", Mode: MotionPreference.Full, Size: new Size(740, 620)),
                (Language: "en", Mode: MotionPreference.Reduced, Size: new Size(820, 700)),
                (Language: "lt", Mode: MotionPreference.Off, Size: new Size(1050, 820))
            })
            {
                LoadNativeControlResources(theme); ThemeManager.SetTheme(theme);
                LocalizationService.SetCulture(scenario.Language); MotionPolicy.Configure(scenario.Mode, false);
                var owner = new Window { Width = scenario.Size.Width, Height = scenario.Size.Height, Content = new Grid(), ShowInTaskbar = false };
                _app.MainWindow = owner; owner.Show(); Pump(40);
                var dialog = new SketchDialog { Owner = owner }; dialog.Show(); dialog.Activate(); Pump(450);
                T Field<T>(string name) => (T)typeof(SketchDialog).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                void Call(string name, params object[] args) => typeof(SketchDialog).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, args);
                var drawing = Field<SketchDocument>("_drawing"); var history = Field<SketchHistory>("_history");
                var shell = (OverlayDialogShell)dialog.Content;
                var card = ControlTree(shell).OfType<Border>().Single(b => b.Name == "DialogCard");
                var ink = (InkCanvas)dialog.FindName("SketchCanvas");
                var cardPosition = card.TranslatePoint(new Point(), shell);
                var viewport = (Border)dialog.FindName("CanvasViewport");
                var footer = (FrameworkElement)dialog.FindName("SketchFooter");
                Require(card.ActualHeight <= dialog.ActualHeight - 47, "Paint card exceeds the owner height.");
                Require(viewport.ActualHeight >= 100, "Drawing viewport lost too much vertical space.");
                Require(viewport.ActualHeight <= LayoutInformation.GetLayoutSlot(viewport).Height + .8,
                    "The drawing viewport exceeds its actual body slot and clips the bottom corners.");
                Require(footer.TransformToAncestor(shell).TransformBounds(new Rect(footer.RenderSize)).Bottom <= shell.ActualHeight - 23, "Paint footer is clipped.");
                var scroll = (ScrollViewer)dialog.FindName("CanvasScroll");
                Require(scroll.ScrollableWidth <= 1 && scroll.ScrollableHeight <= 1, "Fit unnecessarily requires scrolling.");
                var paper = (FrameworkElement)dialog.FindName("Paper");
                var paperBounds = paper.TransformToAncestor(viewport).TransformBounds(new Rect(paper.RenderSize));
                Require(paperBounds.Left >= 8 && paperBounds.Top >= 8 && paperBounds.Right <= viewport.ActualWidth - 8 && paperBounds.Bottom <= viewport.ActualHeight - 8,
                    "Fit clips the paper corners or removes its viewport gutter.");
                Require(!((Button)dialog.FindName("AcceptButton")).IsEnabled, "Empty new sketches can be inserted.");
                Call("SelectTool", SketchTool.Marker);
                Require(ink.DefaultDrawingAttributes.IsHighlighter && ink.DefaultDrawingAttributes.Color != Colors.Black,
                    "Highlighter does not have its own usable color.");
                Call("SelectTool", SketchTool.Pen);
                if (scenario.Language == "en" && scenario.Mode == MotionPreference.Full)
                {
                    SaveControlCapture(shell, $"paint-open-{theme}");
                    var a = ink.PointToScreen(new Point(50, 70)); SetCursorPos((int)a.X, (int)a.Y); Pump(35);
                    Require(((System.Windows.Shapes.Ellipse)dialog.FindName("CursorOutline")).Visibility == Visibility.Visible,
                        "The brush footprint is missing over the drawing canvas.");
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); Pump(25);
                    for (var i = 1; i <= 10; i++)
                    {
                        var p = ink.PointToScreen(new Point(50 + i * 10, 70 + Math.Sin(i * .4) * 15));
                        SetCursorPos((int)p.X, (int)p.Y); Pump(12);
                    }
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); Pump(100);
                    Require(drawing.Strokes.Count > 0 && history.CanUndo, "Native freehand input failed to create an undoable stroke.");
                    history.Undo(); Require(drawing.Strokes.Count == 0, "One native freehand gesture was not one undo action."); history.Redo();
                    var originalInk = drawing.Strokes.ToArray();
                    Call("SelectTool", SketchTool.Eraser);
                    var slider = (Slider)dialog.FindName("StrokeWidthSlider");
                    slider.Value = 14; Pump(20);
                    Call("SelectTool", SketchTool.Pen);
                    Require(Math.Abs(slider.Value - 4) < .1, $"Pen did not keep its own width after changing Eraser width ({slider.Value}).");
                    Call("SelectTool", SketchTool.Eraser);
                    Require(Math.Abs(slider.Value - 14) < .1, $"Eraser did not remember its own width ({slider.Value}).");
                    slider.Value = 4; Pump(20);
                    Drag(new Point(105, 45), new Point(105, 105));
                    Require(!drawing.Strokes.SequenceEqual(originalInk), "Native point eraser did not change the stroke.");
                    history.Undo(); Require(drawing.Strokes.SequenceEqual(originalInk), "Point erasing was not undone as one gesture.");
                    Call("SelectTool", SketchTool.StrokeEraser);
                    Drag(new Point(105, 45), new Point(105, 105));
                    Require(drawing.Strokes.Count == 0, "Stroke eraser did not remove the entire stroke in one swipe.");
                    history.Undo(); Require(drawing.Strokes.SequenceEqual(originalInk), "Stroke erasing was not undone as one gesture.");
                    Call("SelectTool", SketchTool.Rectangle);
                    Drag(new Point(180, 90), new Point(320, 165));
                    Require(drawing.Strokes.Count == originalInk.Length + 1, "Native rectangle drag did not commit one shape.");
                    history.Undo(); Require(drawing.Strokes.SequenceEqual(originalInk), "Native shape gesture could not be undone.");
                    Call("SelectTool", SketchTool.Pen);
                    // Canvas shape preset switches aspect ratio and undoes cleanly on new sketches.
                    var presetBox = (ComboBox)dialog.FindName("CanvasPresetBox");
                    Require(presetBox.Visibility == Visibility.Visible && presetBox.Items.Count == 3, "New sketch is missing the 3 canvas shape presets.");
                    presetBox.SelectedIndex = 1; Pump(80);
                    Require(Math.Abs(drawing.Width - 520) < .5 && Math.Abs(drawing.Height - 520) < .5 && drawing.PixelWidth == 1040, "Square canvas preset did not resize the canvas.");
                    presetBox.SelectedIndex = 2; Pump(80);
                    Require(Math.Abs(drawing.Width - 400) < .5 && Math.Abs(drawing.Height - 640) < .5 && drawing.PixelHeight == 1280, "Portrait canvas preset did not resize the canvas.");
                    history.Undo(); history.Undo(); Call("ApplyCanvasState"); Pump(80);
                    Require(Math.Abs(drawing.Width - 640) < .5 && Math.Abs(drawing.Height - 400) < .5, "Undoing canvas presets did not restore Landscape.");
                    // Brush size bracket shortcut updates width.
                    dialog.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(dialog)!, Environment.TickCount, System.Windows.Input.Key.OemCloseBrackets)
                        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
                    Require(Math.Abs(slider.Value - 5) < .1, $"']' shortcut did not increase brush width ({slider.Value}).");
                    slider.Value = 4; Pump(20);

                    void Drag(Point start, Point end)
                    {
                        var first = ink.PointToScreen(start); SetCursorPos((int)first.X, (int)first.Y); Pump(30);
                        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); Pump(20);
                        for (var i = 1; i <= 8; i++)
                        {
                            var point = ink.PointToScreen(start + (end - start) * (i / 8d));
                            SetCursorPos((int)point.X, (int)point.Y); Pump(12);
                        }
                        if (ink.EditingMode == InkCanvasEditingMode.None)
                            Require(typeof(SketchInkPreview).GetField("_strokes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog.FindName("ShapePreview")) is StrokeCollection { Count: > 0 },
                                "Shape drag has no live preview before release.");
                        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); Pump(80);
                    }
                }
                foreach (var tool in new[] { SketchTool.Line, SketchTool.Arrow, SketchTool.Rectangle, SketchTool.Ellipse })
                {
                    Call("SelectTool", tool);
                    Require(ink.Cursor == System.Windows.Input.Cursors.Cross, $"{tool} has no visible shape cursor.");
                    ink.Cursor = System.Windows.Input.Cursors.Hand;
                    Call("ResetPan");
                    Require(ink.Cursor == System.Windows.Input.Cursors.Cross, $"Panning loses the {tool} cursor.");
                    history.Begin(); drawing.Strokes.Add(SketchShapes.Create(tool,
                        new Point(190, 50 + (int)tool * 35), new Point(450, 95 + (int)tool * 35), new DrawingAttributes { Color = Colors.SlateBlue, Width = 3, Height = 3 }, false)); history.Commit();
                }
                Call("SelectTool", SketchTool.Pen);
                Require(ink.Cursor == System.Windows.Input.Cursors.None, "Brush footprint has a duplicate system cursor.");
                Call("Help_Click", dialog, new RoutedEventArgs()); Pump(100);
                var help = Field<Popup>("_help");
                Require(help.IsOpen && ControlTree(help.Child).OfType<TextBlock>().Any(t => t.Text.Contains("Shift")),
                    "Drawing tips are not available from the help button.");
                var helpBounds = help.Child.PointToScreen(new Point());
                var helpButton = (Button)dialog.FindName("HelpButton");
                Require(helpBounds.Y < helpButton.PointToScreen(new Point()).Y, "Drawing tips did not open above the footer.");
                if (scenario.Mode == MotionPreference.Full)
                    SaveControlCapture(ControlTree(help.Child).OfType<SurfaceMaterialBorder>().Single(), $"paint-help-{theme}-{scenario.Language}");
                dialog.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(dialog)!, Environment.TickCount, System.Windows.Input.Key.Escape)
                    { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
                Require(!help.IsOpen && dialog.IsVisible, "Escape does not dismiss drawing tips independently.");
                Call("Help_Click", dialog, new RoutedEventArgs()); Pump(50);
                help = Field<Popup>("_help");
                Call("InkColor_Click", dialog, new RoutedEventArgs()); Pump(50);
                Require(!help.IsOpen, "Opening a palette leaves the help popup on top.");
                Field<Popup>("_palette").IsOpen = false;
                Call("UpdateHistoryButtons"); Pump(50);
                Require((card.TranslatePoint(new Point(), shell) - cardPosition).Length < 1, "Inking moves or recenters the dialog card.");
                Require(((Button)dialog.FindName("AcceptButton")).IsEnabled, "Drawn sketches cannot be inserted.");
                var footerBefore = footer.TranslatePoint(new Point(), shell);
                Call("SetZoom", 2d, false); Pump(75);
                Require(scroll.ScrollableWidth > 0, "Canvas zoom does not expose panning space.");
                Require((footer.TranslatePoint(new Point(), shell) - footerBefore).Length < 1, "Zoom moves the footer or tools.");
                Call("Fit_Click", dialog, new RoutedEventArgs()); Pump(50);
                var bytes = SketchPngCodec.Encode(drawing);
                Require(SketchPngCodec.Open(bytes).Strokes.Count == drawing.Strokes.Count, "Paint data cannot be reopened.");
                if (scenario.Mode == MotionPreference.Full) SaveControlCapture(shell, $"paint-{theme}-{scenario.Language}");
                Call("InkColor_Click", dialog, new RoutedEventArgs()); Pump(100);
                var palette = Field<Popup>("_palette");
                Require(palette.IsOpen && ControlTree(palette.Child).OfType<ToggleButton>().Any(b => b.IsChecked == true), "Ink palette lost its selected-color ring.");
                palette.IsOpen = false;
                typeof(DialogWindow).GetProperty("IsLeaving", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(dialog, true);
                dialog.Close(); Pump(60);
                var reopened = new SketchDialog(bytes) { Owner = owner }; reopened.Show(); Pump(250);
                Require(((ComboBox)reopened.FindName("CanvasPresetBox")).Visibility == Visibility.Collapsed, "Canvas shape preset should be hidden when editing an existing image.");
                Require(!reopened.HasChanges && reopened.SketchPngBytes is null, "Opening an existing sketch marks it changed.");
                typeof(SketchDialog).GetMethod("Insert_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(reopened, new object[] { reopened, new RoutedEventArgs() });
                Pump(250);
                Require(!reopened.HasChanges && reopened.SketchPngBytes is null && !reopened.IsVisible,
                    "Unchanged acceptance re-encodes the picture or fails to close.");
                owner.Close(); Pump(80);
                var line = $"{theme}/{scenario.Language}/{scenario.Mode}: fit, pinned controls, history, shapes, zoom, palette, PNG reopening and layout passed ({drawing.Strokes.Count} strokes).";
                report.Add(line); Console.WriteLine(line);
            }
        }
        finally { mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); SetCursorPos(pointer.X, pointer.Y); if (foreground != IntPtr.Zero) SetForegroundWindow(foreground); }
        File.WriteAllLines(Path.Combine(_output, "checks.txt"), report);
    }

}
