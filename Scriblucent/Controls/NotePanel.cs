using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Controls;

/// <summary>What is looked for in a note, and what stays marked as shown while the note is open.</summary>
/// <param name="Key">The card, question or branch it is asked for.</param>
/// <param name="Find">Looks it up; runs away from the window's thread.</param>
/// <param name="Own">The note linked to this part alone, before the document's.</param>
/// <param name="Relink">Links this part to another note.</param>
internal sealed record NoteQuestion(object Key, Func<NotePlaces, PlacesFound> Find, Guid? Own = null, Action<Guid>? Relink = null)
{
    /// <summary>Where something found in the note stands there.</summary>
    internal static NoteQuestion Of(ReviewItem item, string above = "") => item.Finding switch
    {
        { Update: { Old.Item.Kind: "NODE" } update } => new(item, places => places.FindPiece(update.Item.Source) ?? places.FindBranch(update.Item.Answer, above, false)),
        { Update: { } update } => new(item, places => places.FindPiece(update.Item.Source) ?? places.Find(update.Item.Question, update.Item.Answer)),
        { Branch: { } branch } => new(item, places => places.FindBranch(branch.Under is null ? branch.Main : branch.Ideas[0].Text, branch.Under is null ? "" : branch.Main, branch.Under is null)),
        _ => throw new NotSupportedException()
    };
}

/// <summary>The linked note itself beside a card, a quiz's results or a map, a card of its own on their sheet,
/// opened where it speaks of what was asked, to be read on from there. It never changes the note.</summary>
internal sealed class NotePanel : Border
{
    private const double Least = 300, Most = 720;
    /// <summary>The sheet that shows around the card, less where the document ends beside it, and the card's line.</summary>
    private const double Air = 10, Beside = 6, Line = 1;

    private readonly DocumentBar _bar;
    private readonly Grid _root;
    private readonly LayoutRevealHost _host;
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 2, 0) };
    private readonly Button _previous, _next, _open, _close, _openNote, _another;
    private readonly StackPanel _maybe;
    private readonly TextBlock _maybeText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _nothing = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(28, 64, 28, 0) };
    private readonly TextBlock _nothingTitle = new() { FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _nothingText = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 16) };
    private readonly Grid _page = new() { Margin = new Thickness(WebEditorLook.Inset, 0, WebEditorLook.Inset, WebEditorLook.Inset) };

    private NoteQuestion? _asked;
    private Guid _note;
    private PlacesFound _found = PlacesFound.Nothing;
    private int _at;
    private bool _unavailable;

    private WebEditorSurface? _surface;
    /// <summary>The note the page holds, as it was then.</summary>
    private (Guid Note, string Content, NotePlaces Places)? _shown;
    private int _asking;

    /// <summary>What is shown changed, or that nothing is, or which note there is to show.</summary>
    internal event Action? Changed;
    /// <summary>The keyboard was in the note, which is going away.</summary>
    internal event Action? Left;

    /// <param name="root">The editor's own grid of rows. Its document gives way to the panel, everything
    /// else stands over both.</param>
    internal NotePanel(DocumentBar bar, Grid root, int row, int rows = 1)
    {
        (_bar, _root) = (bar, root);
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (UIElement child in root.Children)
            if (Grid.GetRow(child) < row) Grid.SetColumnSpan(child, 2);
        var card = new Border { Margin = new Thickness(Beside, Air, Air, Air), BorderThickness = new Thickness(Line) };
        card.SetResourceReference(CornerRadiusProperty, "Radius.Card");
        card.SetResourceReference(BorderBrushProperty, "SidebarSeparator");
        card.SetResourceReference(BackgroundProperty, "ContentInsetSurface");

        _previous = Icon(AppIconKind.ChevronUp, () => Step(-1));
        _next = Icon(AppIconKind.ChevronDown, () => Step(1));
        _open = Icon(AppIconKind.Notes, OpenNote);
        _close = Icon(AppIconKind.Close, Close);
        _openNote = Word(OpenNote);
        _another = Word(LinkAnother);
        _title.SetResourceReference(TextBlock.FontSizeProperty, "Type.SectionTitle");
        foreach (var text in new[] { _title, _nothingTitle }) text.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
        foreach (var text in new[] { _count, _maybeText, _nothingText }) text.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
        foreach (var text in new[] { _maybeText, _nothingText }) text.SetResourceReference(TextBlock.FontSizeProperty, "Type.Body");
        _count.SetResourceReference(TextBlock.FontSizeProperty, "Type.Meta");
        _nothingTitle.SetResourceReference(TextBlock.FontSizeProperty, "Type.SectionTitle");
        var glass = new AppIcon { Kind = AppIconKind.Search, Width = 15, Height = 15, Margin = new Thickness(0, 0, 9, 0) };
        glass.SetResourceReference(AppIcon.ForegroundProperty, "TextColorSecondary");
        _maybe = Row(glass, _maybeText);
        _maybe.Margin = new Thickness(WebEditorLook.Inset + WebEditorLook.TextInset, -2, 16, 12);

        var right = Row(_open, _close);
        DockPanel.SetDock(right, Dock.Right);
        var places = Row(_count, _previous, _next);
        DockPanel.SetDock(places, Dock.Right);
        // The name stands over the note's words, and the last mark as far from its side.
        var head = new DockPanel { Margin = new Thickness(WebEditorLook.Inset + WebEditorLook.TextInset, 10, 13, 8), MinHeight = 32 };
        foreach (var part in new UIElement[] { right, places, _title }) head.Children.Add(part);
        foreach (var part in new UIElement[] { _nothingTitle, _nothingText, _openNote, _another }) _nothing.Children.Add(part);
        var body = new Grid();
        body.Children.Add(_page); body.Children.Add(_nothing);
        var layers = new DockPanel();
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(_maybe, Dock.Top);
        foreach (var part in new UIElement[] { head, _maybe, body }) layers.Children.Add(part);
        card.Child = layers;
        var all = new Grid();
        all.Children.Add(card);
        AddGrip(all);
        Child = all;
        Visibility = Visibility.Collapsed;

        // From the edge of the document beside it to the edge of the sheet.
        _host = new LayoutRevealHost { Child = this, Margin = new Thickness(-24, 0, 24, 0) };
        Grid.SetRow(_host, row); Grid.SetRowSpan(_host, rows); Grid.SetColumn(_host, 1);
        root.Children.Add(_host);
        root.SizeChanged += (_, _) => Fit();
        ThemeManager.ThemeChanged += OnLook;
        AppSettingsService.HeadingStylesChanged += OnLook;
        MotionPolicy.Changed += OnMotion;
        LocalizationService.CultureChanged += OnLook;
        bar.Relinked += OnRelinked;
    }

    private static StackPanel Row(params UIElement[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var part in parts) row.Children.Add(part);
        return row;
    }

    private static Button Icon(AppIconKind kind, Action click)
    {
        var button = new Button { Content = new AppIcon { Kind = kind, Width = 16, Height = 16 }, Focusable = false };
        button.SetResourceReference(StyleProperty, "QuietIconButtonStyle");
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Word(Action click)
    {
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
        button.SetResourceReference(StyleProperty, "QuietWordButtonStyle");
        button.Click += (_, _) => click();
        return button;
    }

    private static string Text(string key) => LocalizationService.GetString(key);

    // Asking

    internal bool IsOpen { get; private set; }
    /// <summary>The document is linked to a note that is there.</summary>
    internal bool HasNote => _bar.NoteFor(null) is not null;
    /// <summary>What the panel shows now, null when it is closed.</summary>
    internal object? Shows => IsOpen ? _asked?.Key : null;

    /// <summary>Shows it, or closes the panel when it is what is shown.</summary>
    internal void Toggle(NoteQuestion question)
    {
        if (question.Key.Equals(Shows)) Close();
        else _ = ShowAsync(question);
    }

    /// <param name="again">It is shown already: only what changed in the note meanwhile matters.</param>
    internal async Task ShowAsync(NoteQuestion question, bool again = false)
    {
        if (_bar.Notes is not { } notes || _bar.NoteFor(question.Own) is not { } note) { Close(); return; }
        var asking = ++_asking;
        (_note, _asked) = (note, question);
        if (!IsOpen)
        {
            IsOpen = true;
            (_found, _unavailable) = (new([], true), false);
            Tell();
            Fit();
            SlideIn();
        }
        Changed?.Invoke();
        try
        {
            if (notes.Page(note) is not { } page) throw new System.IO.InvalidDataException("The linked note cannot be read.");
            var content = page.Content.ToJsonString();
            var held = _shown is { } shown && shown.Note == note && shown.Content == content && _surface is { IsReady: true };
            if (again && held) return;
            var title = NoteContentReader.GivenTitle(page.Note.Title);
            var places = held ? _shown!.Value.Places : await Task.Run(() => new NotePlaces(ScribDocMarkdown.Write(ScribDoc.Parse(content), title)));
            var found = await Task.Run(() => question.Find(places));
            if (asking != _asking) return;
            (_found, _at, _unavailable) = (found, 0, false);
            Tell();
            if (found.Places.Count == 0) return;
            if (!held) await LoadAsync(page, content, places, asking);
            else await ShowPlaceAsync();
            await _settled.Task;
            if (asking != _asking) return;
            if (_surface is { } surface && !_page.IsVisible) await surface.AppearAsync(Tell); else Tell();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (asking != _asking) return;
            CrashLog.Append("NotePanel", error);
            _unavailable = true;
            Tell();
        }
    }

    /// <summary>The note gets ready where pages do, at the size it will have here, so it comes into sight
    /// once, drawn and at its place.</summary>
    private async Task LoadAsync(NoteToShow page, string content, NotePlaces places, int asking)
    {
        DropPage();
        var surface = _surface = WebEditorSpare.Take();
        surface.Failed += _ => { if (ReferenceEquals(_surface, surface)) { DropPage(); _unavailable = true; Tell(); } };
        surface.LinkActivated += OnLink;
        _embedded = new EmbeddedNotes(surface, () => page.Note.Id);
        surface.ShortcutInvoked += name => OnShortcut(surface, name);
        surface.ContextMenuRequested += (at, info) => OnMenu(surface, at, ScribDoc.Flag(info["empty"]) != false, info["place"]?.DeepClone() as JsonObject);
        var background = PageBackground;
        await surface.InitializeAsync(background).WaitAsync(TimeSpan.FromSeconds(15));
        surface.SetBackground(background);
        await surface.LoadAsync(page.Content, WebEditorLook.ForReading(this, background, page.Note));
        if (!ReferenceEquals(_surface, surface)) return;
        _shown = (page.Note.Id, content, places);
        (surface.HorizontalAlignment, surface.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
        (surface.Width, surface.Height) = (Math.Max(1, Width - Beside - Air - 2 * (Line + WebEditorLook.Inset)), Math.Max(1, _page.ActualHeight));
        await ShowPlaceAsync();
        await surface.PaintedAsync();
        await _settled.Task;
        if (!ReferenceEquals(_surface, surface)) return;
        WebEditorSpare.ReleaseParking(surface);
        surface.ClearValue(WidthProperty); surface.ClearValue(HeightProperty);
        surface.ClearValue(HorizontalAlignmentProperty); surface.ClearValue(VerticalAlignmentProperty);
        _page.Children.Add(surface);
        surface.SetActive(true);
        WebEditorSpare.Schedule(TimeSpan.FromMilliseconds(600));
        // Asked for something else meanwhile: that is shown now.
        if (asking != _asking) await ShowPlaceAsync();
    }

    private async Task ShowPlaceAsync()
    {
        if (_surface is not { IsReady: true } surface || _found.Places.Count == 0) return;
        await surface.RequestAsync(HostMessage.ShowPlace, new JsonObject { ["place"] = _found.Places[_at].ToJson() });
    }

    private async void Step(int by)
    {
        if (_found.Places.Count < 2) return;
        _at = (_at + by + _found.Places.Count) % _found.Places.Count;
        Tell();
        try { await ShowPlaceAsync(); }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or System.IO.IOException or ObjectDisposedException) { }
    }

    internal void Close()
    {
        if (!IsOpen) return;
        var hadKeyboard = IsKeyboardFocusWithin;
        _asking++;
        IsOpen = false;
        _asked = null;
        SlideOut();
        Changed?.Invoke();
        if (hadKeyboard) Left?.Invoke();
    }

    /// <summary>Ends when the panel stands open, or is closed before that. The page is a native view, which
    /// follows a moving edge late and costs it frames: it comes in only then.</summary>
    private TaskCompletionSource _settled = new();
    private int _slide;
    private bool _moves;
    private ResizeHold? _hold;

    /// <summary>It starts to come in or to go.</summary>
    internal event Action? Moving;
    /// <summary>How much more room it is about to take, less than nothing while it goes: what stands beside
    /// it can settle at once for the room it will have.</summary>
    internal double StillToTake => _moves ? (IsOpen ? Width : 0) - _root.ColumnDefinitions[1].ActualWidth : 0;

    private void SlideIn()
    {
        var slide = ++_slide;
        PutPageAway();
        var settled = _settled = new();
        void Slide()
        {
            if (slide == _slide) MoveEdge(true, () => settled.TrySetResult());
        }
        void OnLoaded(object sender, RoutedEventArgs e) { _host.Loaded -= OnLoaded; Slide(); }
        // Just made, it is not in the window yet, and nothing slides there.
        if (_host.IsLoaded) Slide(); else _host.Loaded += OnLoaded;
    }

    /// <summary>The page's picture leaves with the panel.</summary>
    private async void SlideOut()
    {
        var slide = ++_slide;
        _settled.TrySetResult();
        if (_page.IsVisible && _surface is IWindowMotionParticipant page) await page.FreezeAsync();
        if (slide == _slide) MoveEdge(false, PutPageAway);
    }

    /// <summary>The document is laid out beside the edge on every frame; what only moves there is held as pictures.</summary>
    private void MoveEdge(bool open, Action arrived)
    {
        _hold?.Release();
        _moves = true;
        Moving?.Invoke();
        var now = Visibility;
        _hold = ResizeHold.Begin(_root, atEnd => { Visibility = !atEnd ? now : open ? Visibility.Visible : Visibility.Collapsed; _root.UpdateLayout(); });
        UiMotion.AnimateLayoutReveal(this, open, () => { _hold?.Release(); _hold = null; _moves = false; arrived(); }, Orientation.Horizontal);
    }

    private void PutPageAway()
    {
        _page.Visibility = Visibility.Hidden;
        (_surface as IWindowMotionParticipant)?.Thaw();
    }

    /// <summary>The editor closes.</summary>
    internal void Leave()
    {
        _asking++; _slide++;
        IsOpen = false;
        _settled.TrySetResult();
        _bar.Relinked -= OnRelinked;
        ThemeManager.ThemeChanged -= OnLook;
        AppSettingsService.HeadingStylesChanged -= OnLook;
        MotionPolicy.Changed -= OnMotion;
        LocalizationService.CultureChanged -= OnLook;
        DropPage();
    }

    private EmbeddedNotes? _embedded;

    private void DropPage()
    {
        if (_surface is not { } surface) return;
        (_surface, _shown) = (null, null);
        _embedded?.Dispose();
        _page.Children.Remove(surface);
        WebEditorSpare.ReleaseParking(surface);
        surface.Dispose();
    }

    internal void SetActive(bool active)
    {
        _surface?.SetActive(active);
        // The note may have been written in meanwhile.
        if (active && IsOpen && _shown is not null) Dispatcher.BeginInvoke(() => { if (IsOpen && _asked is { } asked) _ = ShowAsync(asked, again: true); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // What it says

    private void Tell()
    {
        var name = _bar.Notes?.Title(_note);
        _title.Text = string.IsNullOrWhiteSpace(name) ? Text("Untitled") : name.Trim();
        _title.ToolTip = _title.Text;
        var (count, shown) = (_found.Places.Count, !_unavailable && (_found.IsSure || _found.Places.Count > 0));
        _count.Text = string.Format(Text("NotePlaceCountFormat"), _at + 1, count);
        _count.Visibility = _previous.Visibility = _next.Visibility = Shown(shown && count > 1);
        _maybe.Visibility = Shown(shown && !_found.IsSure);
        _maybeText.Text = Text("NotePlaceMaybe");
        _page.Visibility = shown && _settled.Task.IsCompleted ? Visibility.Visible : Visibility.Hidden;
        _nothing.Visibility = Shown(!shown);
        _open.Visibility = Shown(shown);
        _nothingTitle.Text = Text(_unavailable ? "NotePanelUnavailable" : "NotePlaceNone");
        _nothingText.Text = _unavailable ? "" : string.Format(Text("NotePlaceNoneFormat"), _title.Text);
        _openNote.Content = Text("NotePanelOpen");
        _another.Content = Text("NotePanelLinkAnother");
        Label(_previous, "NotePlacePrevious"); Label(_next, "NotePlaceNext"); Label(_open, "NotePanelOpenHere"); Label(_close, "Close");
    }

    private static void Label(Button button, string key)
    {
        button.ToolTip = Text(key);
        AutomationProperties.SetName(button, Text(key));
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private Color PageBackground => WebEditorLook.ResourceColor(this, "ContentInsetSurface", Colors.White);

    private void OnMotion() => OnLook(null, EventArgs.Empty);

    private void OnLook(object? sender, EventArgs e)
    {
        if (_asked is not null) Tell();
        if (_surface is not { IsReady: true } surface || _shown is not { } shown || _bar.Notes?.Page(shown.Note) is not { } page) return;
        surface.SetBackground(PageBackground);
        surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = WebEditorLook.ForReading(this, PageBackground, page.Note) });
    }

    // Its buttons and keys

    /// <summary>To be written in where it is shown.</summary>
    private void OpenNote() => _bar.Notes?.Open(_note, !_unavailable && _found.Places.Count > 0 && _found.Places[_at] is { Start: not "" } place ? place.ToJson() : null);

    private void LinkAnother()
    {
        if (_asked is not { } asked || Window.GetWindow(this) is not { } owner || _bar.Notes?.Choose(owner, _note) is not { } chosen) return;
        if (asked.Own != _note || asked.Relink is null) { _bar.Relink(chosen); return; }
        asked.Relink(chosen);
        _ = ShowAsync(asked with { Own = chosen });
    }

    /// <summary>The document was linked to another note, or to none.</summary>
    private void OnRelinked()
    {
        if (IsOpen && _asked is { } asked && _bar.NoteFor(asked.Own) != _note) _ = ShowAsync(asked);
        Changed?.Invoke();
    }

    private void OnLink(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "http" or "https" or "mailto") NoteEditorWindow.OpenOutside(uri);
        else if (uri.Scheme == NoteEditorWindow.InternalNoteLinkScheme && Guid.TryParse(uri.Host, out var note)) _bar.Notes?.Open(note, null);
    }

    private void OnShortcut(WebEditorSurface surface, string name)
    {
        if (Window.GetWindow(this) is EditorWorkspaceWindow workspace && workspace.HandleEditorShortcut(name)) return;
        if (name == "escape") Close();
        else if (name is "ctrl+c" or "ctrl+insert") CopyFrom(surface);
    }

    /// <param name="place">What was clicked on.</param>
    private void OnMenu(WebEditorSurface surface, Point at, bool empty, JsonObject? place)
    {
        var menu = new ContextMenu();
        void Item(string key, string gesture, bool enabled, Action act)
        {
            var item = new MenuItem { Header = Text(key), InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        Item("Copy", "Ctrl+C", !empty, () => CopyFrom(surface));
        Item("SelectAll", "Ctrl+A", true, () => surface.Command(EditorCommand.SelectAll));
        menu.Items.Add(new Separator());
        Item("NotePanelEdit", "", true, () => _bar.Notes?.Open(_note, place));
        (menu.HorizontalOffset, menu.VerticalOffset) = (menu.HorizontalOffset + at.X, menu.VerticalOffset + at.Y);
        menu.Closed += (_, _) => surface.Focus();
        UiMotion.OpenContextMenu(menu, surface, System.Windows.Controls.Primitives.PlacementMode.Relative);
        menu.Focus();
    }

    /// <summary>The chosen words as text for anywhere, and whole, with their tables and pictures, for a note.</summary>
    private static async void CopyFrom(WebEditorSurface surface)
    {
        try
        {
            var reply = await surface.RequestAsync(HostMessage.CopySelection, []);
            if (ScribDoc.Text(reply["text"]) is not { Length: > 0 } text || reply["slice"]?.DeepClone() is not JsonObject slice) return;
            var data = new DataObject();
            data.SetText(text, TextDataFormat.UnicodeText);
            data.SetData(DocumentFragment.ClipboardFormat, await Task.Run(() => DocumentFragment.Capture(slice, WebEditorHost.MediaDirectory).ToJsonString()));
            if (ScribDoc.Text(reply["html"]) is { Length: > 0 } html) data.SetData(DataFormats.Html, ClipboardHtml.Wrap(await ClipboardHtml.WithPicturesAsync(html)));
            if (ScribDoc.Text(reply["grid"]) is { } grid) data.SetData(NoteTableData.ClipboardGridFormat, grid);
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or System.IO.IOException or ObjectDisposedException or System.Runtime.InteropServices.ExternalException)
        {
            CrashLog.Append("NotePanelCopy", error);
        }
    }

    // Its width

    /// <summary>As wide as it was last made, but never more than half of a small window.</summary>
    private void Fit()
    {
        if (_dragging) return;
        Width = Math.Clamp(AppSettingsService.Load().NotePanelWidth, Least, Math.Max(Least, Math.Min(Most, (_root.ActualWidth - 48) / 2)));
    }

    private bool _dragging;

    private void AddGrip(Grid layers)
    {
        // The straight part of the card's side, between its corners.
        var line = new Border { Width = 2, Margin = new Thickness(Beside, Air + 14, 0, Air + 14), HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0, IsHitTestVisible = false };
        line.SetResourceReference(BackgroundProperty, "AccentRimBrush");
        var grip = new Border { Width = Beside + 4, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Cursor = Cursors.SizeWE };
        layers.Children.Add(line); layers.Children.Add(grip);
        double startX = 0, startWidth = 0;
        void ShowLine(bool shown) => UiMotion.Run(line, [UiMotion.Track(shown ? 140 : 180, UiMotion.OutSine, line.Opacity, shown ? .9 : 0, value => line.Opacity = value)]);
        double At(MouseEventArgs e) => e.GetPosition(_root).X;
        grip.MouseEnter += (_, _) => ShowLine(true);
        grip.MouseLeave += (_, _) => { if (!_dragging) ShowLine(false); };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            (_dragging, startX, startWidth) = (true, At(e), ActualWidth);
            grip.CaptureMouse();
            if (_page.IsVisible) _ = _surface?.FollowAsync(() => _dragging);
        };
        grip.MouseMove += (_, e) => { if (_dragging) Width = Math.Clamp(startWidth + startX - At(e), Least, Math.Max(Least, Math.Min(Most, _root.ActualWidth - 48 - Least))); };
        void End()
        {
            if (!_dragging) return;
            _dragging = false;
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            if (!grip.IsMouseOver) ShowLine(false);
            var settings = AppSettingsService.Load();
            settings.NotePanelWidth = Width;
            AppSettingsService.Save(settings);
        }
        grip.MouseLeftButtonUp += (_, e) => { e.Handled = true; End(); };
        grip.LostMouseCapture += (_, _) => End();
    }
}
