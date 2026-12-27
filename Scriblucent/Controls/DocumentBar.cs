using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.Controls;

/// <summary>The bar at the top of every document editor. At its left the title, whether it is saved,
/// the note it is linked to and the mark of what AI made; at its right the editor's own tools. The
/// row of tags opens under it.</summary>
[ContentProperty(nameof(Tools))]
public sealed class DocumentBar : StackPanel
{
    private readonly EditorCommandPanel _tools = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _rows = new();
    private readonly Button _link = new() { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    private readonly IconLabel _linkLabel = new() { Kind = AppIconKind.Link };
    private readonly SurfaceMaterialBorder _aiBadge = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Visibility = Visibility.Collapsed };
    private readonly Border _tagsRow = new() { Margin = new Thickness(38, 8, 38, 0), Visibility = Visibility.Collapsed };
    private UIElement? _above;
    private NoteLinks? _notes;

    public TextBox TitleBox { get; } = new() { FontWeight = FontWeights.SemiBold };
    public TextBox TagsBox { get; } = new();
    public EditorTitleStatus Status { get; } = new();

    /// <summary>The editor's tools, left to right; the main one last.</summary>
    public UIElementCollection Tools => _tools.Children;

    /// <summary>What stands over the title, such as the way to a page.</summary>
    public UIElement? Above
    {
        get => _above;
        set { if (_above is not null) _rows.Children.Remove(_above); if ((_above = value) is not null) _rows.Children.Insert(0, value!); }
    }

    /// <summary>The title, the tags or the linked note was changed.</summary>
    public event Action? Changed;
    /// <summary>Another note was linked, or none.</summary>
    internal event Action? Relinked;
    /// <summary>What AI does or did in this set.</summary>
    internal AiLine Ai { get; }
    /// <summary>That the note was written on since, and what is new there.</summary>
    internal NewsLine News { get; }
    // What is hidden for a while is hidden here: a reveal sets the visibility of its own host as it ends.
    private readonly Decorator _aiPlace, _newsPlace, _tagsPlace;
    private bool _onlyTools;
    /// <summary>One of the two stands above the set.</summary>
    internal bool HasLine => Ai.IsOpen || News.IsOpen;
    internal event Action? LinesChanged;

    /// <summary>One at a time: that the note changed goes before that AI made the set.</summary>
    internal void ShowLines()
    {
        _aiPlace.Visibility = _onlyTools || News.IsOpen ? Visibility.Collapsed : Visibility.Visible;
        _newsPlace.Visibility = _tagsPlace.Visibility = _onlyTools ? Visibility.Collapsed : Visibility.Visible;
        LinesChanged?.Invoke();
    }

    /// <summary>The editor of a set, which the lines tell of.</summary>
    internal void Tell(IStudySetEditor editor) => Ai.Editor = News.Editor = editor;

    public DocumentBar()
    {
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        TitleBox.SetResourceReference(StyleProperty, "EmbeddedFieldTextBoxStyle");
        TitleBox.SetResourceReference(Control.FontSizeProperty, "Type.DialogTitle");
        TitleBox.TextChanged += (_, _) => Changed?.Invoke();
        Status.SetResourceReference(StyleProperty, "EditorTitleStatusStyle");
        var title = new Border { Child = Beside(TitleBox, Status) };
        title.SetResourceReference(StyleProperty, "EditorTitleFieldStyle");

        _link.Content = _linkLabel;
        _link.SetResourceReference(StyleProperty, "LinkedNoteButtonStyle");
        _link.Click += (_, _) => { if (LinkedNote is { } id) _notes?.Open(id, null); };
        SurfaceMaterial.SetKind(_aiBadge, SurfaceMaterialKind.Tinted);
        _aiBadge.SetResourceReference(Border.BackgroundProperty, "IconButtonBackground");
        ToolTipService.SetInitialShowDelay(_aiBadge, 180);
        var sparkle = new AppIcon { Kind = AppIconKind.AiGenerated, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        sparkle.SetResourceReference(AppIcon.ForegroundProperty, "TextColorSecondary");
        _aiBadge.Child = sparkle;
        Ai = new AiLine(() => LinkedNote is { } id && _notes?.Title(id) is not null ? id : null, id => _notes?.Markdown(id));
        News = new NewsLine(this);

        var bar = new Border { Child = _rows };
        bar.SetResourceReference(StyleProperty, "EditorChromeStyle");
        ArrivalGroups.SetRole(bar, ArrivalRole.Heading);
        _rows.Children.Add(new Heading(title, _link, new LayoutRevealHost { Child = _aiBadge, VerticalAlignment = VerticalAlignment.Center }, _tools));
        Children.Add(bar);
        Children.Add(_aiPlace = Place(Ai));
        Children.Add(_newsPlace = Place(News));

        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        label.SetResourceReference(MarginProperty, "Field.InlineLabelMargin");
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
        Localize(label, TextBlock.TextProperty, "Tags");
        TagsBox.SetResourceReference(StyleProperty, "EmbeddedFieldTextBoxStyle");
        TagsBox.TextChanged += (_, _) => Changed?.Invoke();
        Localize(TagsBox, ToolTipProperty, "TagsHint");
        Localize(TagsBox, AutomationProperties.NameProperty, "Tags");
        foreach (var box in new[] { TitleBox, TagsBox })
        {
            box.SetResourceReference(Control.ForegroundProperty, "TextColor");
            box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "TextColor");
        }
        _tagsRow.SetResourceReference(StyleProperty, "ChromeInsetFieldBorderStyle");
        var tags = Beside(label, TagsBox); tags.ColumnDefinitions[0].Width = GridLength.Auto; tags.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        _tagsRow.Child = tags;
        Children.Add(_tagsPlace = Place(_tagsRow));
    }

    private static Decorator Place(UIElement line) => new() { Child = new LayoutRevealHost { Child = line } };

    /// <summary>The editor's window finds its parts by these names, as it does those of its own markup.</summary>
    internal void RegisterNames(FrameworkElement editor)
    {
        editor.RegisterName("TitleTextBox", TitleBox);
        editor.RegisterName("TagsTextBox", TagsBox);
        editor.RegisterName("EditedIndicatorText", Status);
    }

    private static Grid Beside(UIElement first, UIElement second)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(second, 1);
        grid.Children.Add(first); grid.Children.Add(second);
        return grid;
    }

    private static void Localize(FrameworkElement element, DependencyProperty property, string key)
        => element.SetBinding(property, new Binding($"[{key}]") { Source = LocalizationProvider.Instance });

    // Tags

    public List<string> Tags => ParseTags(TagsBox.Text);
    internal bool AreTagsOpen { get; private set; }

    internal void SetTags(IEnumerable<string>? tags)
        => TagsBox.Text = tags is null ? string.Empty : string.Join(", ", tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()));

    internal void ShowTags(bool open, bool animate = true)
    {
        AreTagsOpen = open;
        UiMotion.AnimateLayoutReveal(_tagsRow, open, animate: animate);
    }

    /// <summary>While one studies only the bar itself stays.</summary>
    internal void ShowOnlyTools(bool only)
    {
        _onlyTools = only;
        ShowLines();
    }

    internal static List<string> ParseTags(string? typed) => string.IsNullOrWhiteSpace(typed) ? [] :
        [.. typed.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    // The linked note

    internal Guid? LinkedNote { get; private set; }

    internal void Link(NoteLinks? notes, Guid? note) { _notes = notes; LinkedNote = note; ShowLink(); }

    internal NoteLinks? Notes => _notes;

    /// <summary>The note a part of the document comes from: its own, or else the document's. Null when
    /// neither is there any more.</summary>
    internal Guid? NoteFor(Guid? own) => new[] { own, LinkedNote }.FirstOrDefault(note => note is { } id && _notes?.Title(id) is not null);

    internal void Relink(Guid? note)
    {
        if (LinkedNote == note) return;
        LinkedNote = note;
        ShowLink();
        Relinked?.Invoke();
        Changed?.Invoke();
    }

    private string? LinkedTitle => LinkedNote is { } id && _notes?.Title(id) is { } title ? string.IsNullOrWhiteSpace(title) ? MoreMenu.Text("Untitled") : title.Trim() : null;

    private void ShowLink()
    {
        var title = LinkedTitle;
        _link.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        if (title is null) return;
        _linkLabel.Text = title;
        var hint = string.Format(LocalizationService.GetString("QuizLinkedNoteOpenTooltip"), title);
        _link.ToolTip = hint;
        AutomationProperties.SetName(_link, hint);
    }

    /// <summary>The part of an editor's "..." that every document has: its tags, its linked note and
    /// its history.</summary>
    internal MoreMenu AddTo(MoreMenu menu, Action openHistory)
    {
        menu.Add(AppIconKind.Tag, "Tags", () => { ShowTags(!AreTagsOpen); if (AreTagsOpen) TagsBox.Focus(); });
        if (_notes is { } notes)
        {
            void Choose() { if (Window.GetWindow(this) is { } owner && notes.Choose(owner, LinkedNote) is { } chosen) Relink(chosen); }
            if (LinkedTitle is not { } title) menu.Add(AppIconKind.Link, "LinkNote", Choose);
            else menu.Sub(AppIconKind.Link, "LinkedNote", title, inner => inner
                .Add(AppIconKind.None, "LinkedNoteOpen", () => notes.Open(LinkedNote!.Value, null))
                .Add(AppIconKind.None, "LinkedNoteChange", Choose)
                .Line()
                .Add(AppIconKind.None, "LinkedNoteRemove", () => Relink(null), danger: true));
        }
        return menu.Add(AppIconKind.History, "History", openHistory);
    }

    // What AI made

    /// <summary>Tells that AI made this document: a small mark, and until it was closed the line above it.</summary>
    internal void ShowAiMade(string? model, string madeWith, bool dismissed)
    {
        var made = !string.IsNullOrWhiteSpace(model) && AiFeatureGate.IsEnabled;
        _aiBadge.ToolTip = made ? LocalizationService.FormatAiGeneratedTooltip(madeWith, model!.Trim(), includeReviewDisclaimer: !dismissed) : null;
        UiMotion.AnimateLayoutReveal(_aiBadge, made, axis: Orientation.Horizontal, animate: IsLoaded);
        Ai.Show(made && !dismissed, animate: IsLoaded);
        if (IsLoaded) News.Check();
    }

    /// <summary>One line while everything fits. In a narrower window the tools' words go first, and then
    /// the tools stand under the title.</summary>
    private sealed class Heading : Panel
    {
        private const double TitleRoom = 240, Gap = 14;
        private readonly FrameworkElement _title, _link, _mark;
        private readonly EditorCommandPanel _tools;
        private bool _stacked;

        internal Heading(FrameworkElement title, FrameworkElement link, FrameworkElement mark, EditorCommandPanel tools)
        {
            (_title, _link, _mark, _tools) = (title, link, mark, tools);
            foreach (var child in new UIElement[] { title, link, mark, tools }) Children.Add(child);
        }

        protected override Size MeasureOverride(Size available)
        {
            var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _tools.IsCompact = false; _tools.Measure(endless);
            bool Fits() => _tools.DesiredSize.Width + TitleRoom <= available.Width;
            if (!Fits()) { _tools.IsCompact = true; _tools.Measure(endless); }
            if (_stacked = !Fits()) { _tools.IsCompact = false; _tools.Measure(new Size(available.Width, double.PositiveInfinity)); }
            var room = _stacked ? available.Width : available.Width - _tools.DesiredSize.Width - Gap;
            _mark.Measure(endless);
            room -= _mark.DesiredSize.Width;
            _link.Measure(new Size(double.IsInfinity(room) ? room : Math.Max(0, Math.Min(room - 120, room * .45)), double.PositiveInfinity));
            _title.Measure(new Size(Math.Max(0, room - _link.DesiredSize.Width), double.PositiveInfinity));
            var line = Math.Max(_title.DesiredSize.Height, Math.Max(_link.DesiredSize.Height, _mark.DesiredSize.Height));
            var width = double.IsInfinity(available.Width) ? _title.DesiredSize.Width + _link.DesiredSize.Width + _mark.DesiredSize.Width + _tools.DesiredSize.Width : available.Width;
            return new Size(width, _stacked ? line + 4 + _tools.DesiredSize.Height : Math.Max(line, _tools.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size size)
        {
            var tools = _tools.DesiredSize;
            var line = _stacked ? size.Height - tools.Height - 4 : size.Height;
            var x = 0d;
            foreach (var part in new[] { _title, _link, _mark }) { part.Arrange(new Rect(x, 0, part.DesiredSize.Width, line)); x += part.DesiredSize.Width; }
            _tools.Arrange(_stacked ? new Rect(0, line + 4, size.Width, tools.Height) : new Rect(Math.Max(x, size.Width - tools.Width), 0, tools.Width, line));
            return size;
        }
    }
}
