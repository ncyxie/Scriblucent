using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scriblucent.Behaviors;
using Scriblucent.Converters;
using Scriblucent.Icons;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls.PageTree;

/// <summary>
/// A row of the page tree, built in code: a page (its icon, title and folded count), a section's
/// header (its dot, title, chevron and count) or the faint "No pages inside" line. The list reuses
/// a row's container for another row as it scrolls, folds and unfolds; this face then only sets
/// what differs (no bindings to re-attach, no template to load again), and each kind's parts are
/// built once, the first time the container shows that kind.
/// </summary>
internal sealed class PageRowFace : Grid
{
    /// <summary>The tree's one row template: a face, which follows the row it is given.</summary>
    internal static readonly DataTemplate Template = CreateTemplate();

    private static DataTemplate CreateTemplate()
    {
        var template = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(PageRowFace)) };
        template.Seal();
        return template;
    }

    private static readonly GroupAccentConverter GroupAccents = new();

    // A part's own opacity at rest comes from its style, never a value set on it: the hover fades
    // parts by setting theirs and gives them back by clearing it (see PageTreeView.Rest).
    private static Style? _iconAtRest, _iconCurrent;
    private static readonly Style ChevronShown = Shown(typeof(Border), 1), ChevronHidden = Shown(typeof(Border), 0);

    private static Style Shown(Type type, double opacity, Style? basedOn = null)
    {
        var style = new Style(type, basedOn);
        style.Setters.Add(new Setter(OpacityProperty, opacity));
        style.Seal();
        return style;
    }

    /// <summary>A title's tooltip until it opens: the tree then shows the full title, and a
    /// page's place, only where they are not already in sight (see PageTreeView.TitleTipOpening);
    /// otherwise none opens.</summary>
    internal const string TitleTip = "";

    // A tooltip's opening is told to its own element only (it does not rise): the face passes it to
    // its tree, which knows the page's place.
    private void TitleTipOpening(object sender, ToolTipEventArgs e)
    {
        DependencyObject? at = this;
        while (at is not null and not PageTreeView) at = VisualTreeHelper.GetParent(at);
        if (at is PageTreeView tree && _row is { } row) tree.TitleTipOpening((TextBlock)sender, row, e);
        else e.Handled = true;
    }

    private PageRow? _row;
    private PageParts? _page;
    private HeaderParts? _header;
    private TextBlock? _empty;

    public PageRowFace()
    {
        Name = "Row";
        Height = 32;
        Background = Brushes.Transparent;
        DataContextChanged += (_, e) => Show(e.NewValue as PageRow);
    }

    // ---- The row shown ---------------------------------------------------------------------------

    private void Show(PageRow? row)
    {
        if (ReferenceEquals(row, _row)) return;
        if (_row is not null) PropertyChangedEventManager.RemoveHandler(_row, RowChanged, "");
        _row = row;
        if (row is not null) PropertyChangedEventManager.AddHandler(row, RowChanged, "");
        var kind = row is null ? Kind.None : row.IsHeader ? Kind.Header : row.Kind == PageRowKind.Empty ? Kind.Empty : Kind.Page;
        Use(kind);
        if (row is null) return;
        ShowInList(row, null);
        switch (kind)
        {
            case Kind.Page: ShowPage(row, null); break;
            case Kind.Header: ShowHeader(row, null); break;
            case Kind.Empty: ShowEmpty(row); break;
        }
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _row) || _row is not { } row) return;
        ShowInList(row, e.PropertyName);
        if (row.IsHeader) ShowHeader(row, e.PropertyName);
        else if (row.Kind == PageRowKind.Empty) ShowEmpty(row);
        else ShowPage(row, e.PropertyName);
    }

    private enum Kind { None, Page, Header, Empty }

    // The face follows its row in code; its parts take no data of their own. Each part group holds
    // none (a value of its own), so a reused row's new data stops at the face instead of passing
    // through every part (the checkbox is given its row as content).
    private static readonly object? NoData = null;

    // ---- The row's place in the list ----------------------------------------------------------

    private ListBoxItem? _item;
    private FrameworkElement? _line;

    /// <summary>What the row's container shows of it: its name to assistive technology, and,
    /// starting a section after the first, the sidebar's line above it (the row then starting
    /// right below the line, as the sidebar's rows do).</summary>
    private void ShowInList(PageRow row, string? changed)
    {
        if (_item is null)
        {
            // The face is the content of the container's "Body" presenter.
            _item = (TemplatedParent as FrameworkElement)?.TemplatedParent as ListBoxItem;
            _line = _item?.Template?.FindName("SectionLine", _item) as FrameworkElement;
            if (_item is null) return;
            changed = null;
        }
        if (changed is null or nameof(PageRow.Title)) AutomationProperties.SetName(_item, row.Title);
        if (changed is null or nameof(PageRow.Due)) AutomationProperties.SetItemStatus(_item, row.Due > 0 ? DueText(row.Due) : "");
        if (changed is null or nameof(PageRow.SeparatorBefore) && _line is not null)
            _line!.Visibility = row.SeparatorBefore ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Only the shown kind's parts are visible and carry their names (the tree and its
    /// probes find a row's parts by name).</summary>
    private void Use(Kind kind)
    {
        if (kind == Kind.Page) _page ??= new PageParts(this);
        if (kind == Kind.Header) _header ??= new HeaderParts(this);
        if (kind == Kind.Empty && _empty is null)
        {
            _empty = new TextBlock { Opacity = .75, DataContext = NoData };
            _empty.SetResourceReference(StyleProperty, "SidebarLabelTextStyle");
            _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
            Children.Add(_empty);
        }
        _page?.Use(kind == Kind.Page);
        _header?.Use(kind == Kind.Header);
        if (_empty is not null) _empty.Visibility = kind == Kind.Empty ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static string DueText(int due) => string.Format(Localization.LocalizationService.GetString("FlashcardDueCountFormat"), due);

    private static Thickness Indent(int depth, double extra = 0) => new(Math.Min(depth, 12) * 16 + extra, 0, 14, 0);

    private void ShowEmpty(PageRow row)
    {
        _empty!.Margin = Indent(row.Depth, 48);
        _empty.Text = row.Title;
    }

    // ---- A page ------------------------------------------------------------------------------------

    private void ShowPage(PageRow row, string? changed)
    {
        var parts = _page!;
        if (changed is null or nameof(PageRow.Title)) parts.Title.Text = row.Title;
        if (changed is null or nameof(PageRow.Icon)) parts.Icon.Kind = row.Icon is { } name && Enum.TryParse<AppIconKind>(name, out var kind) ? kind : AppIconKind.Notes;
        if (changed is null or nameof(PageRow.Depth)) parts.Content.Margin = Indent(row.Depth);
        if (changed is null or nameof(PageRow.FoldedCount) or nameof(PageRow.ChildCount) or nameof(PageRow.Expanded)) parts.Count.Text = row.FoldedCount;
        if (changed is null or nameof(PageRow.Due)) parts.ShowDue(row.Due);
        if (changed is null or nameof(PageRow.IsCurrent)) parts.ShowCurrent(row.IsCurrent);
        if (changed is null) parts.ShowChoosing(PageTreeView.GetIsChoosing(this), row);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == PageTreeView.IsChoosingProperty && _row is { } row && _page is { } parts && row.IsPage)
            parts.ShowChoosing((bool)e.NewValue, row);
    }

    /// <summary>A page's parts: the open page's plate (made the first time it is needed), the
    /// icon (or, while choosing, a checkbox in its place), the title and the folded count.</summary>
    private sealed class PageParts
    {
        private readonly PageRowFace _face;
        public readonly Grid Content;
        public readonly AppIcon Icon;
        public readonly TextBlock Title;
        public readonly TextBlock Count;
        private SidebarSelectionSurface? _plate;
        private ContentPresenter? _check;
        private SurfaceMaterialBorder? _due;

        public PageParts(PageRowFace face)
        {
            _face = face;
            Content = new Grid { RenderTransformOrigin = new Point(.5, .5), DataContext = NoData };
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _iconAtRest ??= (Style)face.FindResource("SidebarNavIconStyle");
            _iconCurrent ??= Shown(typeof(AppIcon), 1, _iconAtRest);
            Icon = new AppIcon { Name = "Icon", Style = _iconAtRest };
            Icon.SetResourceReference(AppIcon.ForegroundProperty, "TextColor");
            Title = new TextBlock { Name = "Title", ToolTip = TitleTip };
            Title.ToolTipOpening += face.TitleTipOpening;
            Title.SetResourceReference(StyleProperty, "SidebarLabelTextStyle");
            SetColumn(Title, 1);
            Count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 5, 0) };
            Count.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
            Count.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
            SetColumn(Count, 2);
            Content.Children.Add(Icon); Content.Children.Add(Title); Content.Children.Add(Count);
            face.Children.Add(Content);
        }

        public void Use(bool shown)
        {
            var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            Content.Visibility = visibility;
            Content.Name = shown ? "Content" : "";
            Count.Name = shown ? "Count" : "";
            if (_due is not null) _due.Name = shown ? "Due" : "";
            if (!shown && _plate is not null) _plate.Visibility = Visibility.Collapsed;
        }

        /// <summary>Cards to review: their number on the dashboard card's own badge, where a folded
        /// page has its count (a set of cards has nothing under it to count).</summary>
        public void ShowDue(int due)
        {
            if (due > 0 && _due is null)
            {
                var text = new TextBlock();
                text.SetResourceReference(TextBlock.FontSizeProperty, "Type.Control.Badge");
                text.SetResourceReference(TextBlock.ForegroundProperty, "FlashcardUnknownChipForeground");
                _due = new SurfaceMaterialBorder { Name = "Due", Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = text };
                SurfaceMaterial.SetKind(_due, SurfaceMaterialKind.Tinted);
                _due.SetResourceReference(Border.CornerRadiusProperty, "Radius.Chip");
                _due.SetResourceReference(Border.BackgroundProperty, "FlashcardUnknownChipBackground");
                SetColumn(_due, 2);
                Content.Children.Add(_due);
            }
            if (_due is null) return;
            _due.Visibility = due > 0 ? Visibility.Visible : Visibility.Collapsed;
            Count.Visibility = due > 0 ? Visibility.Collapsed : Visibility.Visible;
            ((TextBlock)_due.Child).Text = due > 999 ? "999+" : due.ToString();
        }

        /// <summary>The open page: its plate at rest (the row's own, so it scrolls with the row),
        /// its title SemiBold and its icon at full strength.</summary>
        public void ShowCurrent(bool current)
        {
            if (current && _plate is null)
            {
                _plate = new SidebarSelectionSurface { Name = "RestPlate", IsHitTestVisible = false, DataContext = NoData };
                _plate.SetResourceReference(SidebarSelectionSurface.FillProperty, "ControlHoverSurfaceWash");
                _plate.SetResourceReference(SidebarSelectionSurface.EdgeProperty, "ControlHoverSurfaceEdge");
                _plate.SetBinding(SidebarSelectionSurface.PaintedWidthProperty, new Binding(nameof(ActualWidth)) { RelativeSource = RelativeSource.Self });
                _face.Children.Insert(0, _plate);
            }
            if (_plate is not null) _plate.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            Icon.Style = current ? _iconCurrent : _iconAtRest;
            if (current) Title.FontWeight = FontWeights.SemiBold;
            else Title.ClearValue(TextBlock.FontWeightProperty);
        }

        /// <summary>Choosing pages: a checkbox stands where the icon was.</summary>
        public void ShowChoosing(bool choosing, PageRow row)
        {
            if (choosing && _check is null)
            {
                _check = new ContentPresenter { Name = "Check", ContentTemplate = (DataTemplate)_face.FindResource("CheckTemplate") };
                Content.Children.Insert(1, _check);
            }
            if (_check is not null)
            {
                _check.Content = choosing ? row : null;
                _check.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
            }
            Icon.Visibility = choosing ? Visibility.Hidden : Visibility.Visible;
        }
    }

    // ---- A section's header ------------------------------------------------------------------------

    private void ShowHeader(PageRow row, string? changed)
    {
        var parts = _header!;
        if (changed is null or nameof(PageRow.Title)) parts.Title.Text = row.Title;
        if (changed is null or nameof(PageRow.FoldedCount) or nameof(PageRow.ChildCount) or nameof(PageRow.Expanded)) parts.Count.Text = row.FoldedCount;
        if (changed is null or nameof(PageRow.Expanded))
        {
            // Folded, a section says so with its chevron.
            parts.Chevron.Style = row.Expanded ? ChevronHidden : ChevronShown;
            SectionChevronMotionBehavior.SetIsExpanded(parts.ChevronIcon, row.Expanded);
        }
        if (changed is null or nameof(PageRow.GroupColor)) parts.ShowMarker(row);
        if (changed is null or nameof(PageRow.Due)) parts.ShowDue(row.Due > 0);
    }

    /// <summary>A header's parts: its marker (the group's dot, a plain dot for a group without
    /// a colour, a star for Favorites), its title, the chevron when folded and the count.</summary>
    private sealed class HeaderParts
    {
        private readonly PageRowFace _face;
        public readonly Grid Content;
        public readonly Border GroupDot;
        public readonly Border PlainDot;
        public readonly AppIcon Star;
        public readonly TextBlock Title;
        public readonly Border Chevron;
        public readonly AppIcon ChevronIcon;
        public readonly TextBlock Count;
        private string? _dotColor = "";
        private Border? _due;

        public HeaderParts(PageRowFace face)
        {
            _face = face;
            Content = new Grid { Margin = new Thickness(0, 0, 14, 0), RenderTransformOrigin = new Point(.5, .5), DataContext = NoData };
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var marker = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            GroupDot = new Border { Name = "GroupDot", Width = 8, Height = 8, CornerRadius = new CornerRadius(4) };
            PlainDot = new Border { Name = "PlainDot", Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Opacity = .55, Visibility = Visibility.Collapsed };
            PlainDot.SetResourceReference(Border.BackgroundProperty, "TextColorSecondary");
            Star = new AppIcon { Name = "Star", Kind = AppIconKind.Star, Width = 14, Height = 14, Visibility = Visibility.Collapsed };
            Star.SetResourceReference(AppIcon.ForegroundProperty, "TextColorSecondary");
            marker.Children.Add(GroupDot); marker.Children.Add(PlainDot); marker.Children.Add(Star);
            Title = new TextBlock { FontWeight = FontWeights.SemiBold, ToolTip = TitleTip };
            Title.ToolTipOpening += face.TitleTipOpening;
            Title.SetResourceReference(StyleProperty, "SidebarLabelTextStyle");
            Title.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
            SetColumn(Title, 1);
            ChevronIcon = new AppIcon { Kind = AppIconKind.ChevronDown, Width = 12, Height = 12, RenderTransformOrigin = new Point(.5, .5) };
            ChevronIcon.SetResourceReference(AppIcon.ForegroundProperty, "TextColorSecondary");
            Chevron = new Border { Width = 20, Height = 20, Margin = new Thickness(4, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Style = ChevronHidden, Child = ChevronIcon };
            SetColumn(Chevron, 2);
            Count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            Count.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
            Count.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
            SetColumn(Count, 4);
            Content.Children.Add(marker); Content.Children.Add(Title); Content.Children.Add(Chevron); Content.Children.Add(Count);
            face.Children.Add(Content);
        }

        public void Use(bool shown)
        {
            Content.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            Content.Name = shown ? "Content" : "";
            Count.Name = shown ? "Count" : "";
            if (_due is not null) _due.Name = shown ? "Due" : "";
            Chevron.Name = shown ? "Chevron" : "";
        }

        /// <summary>Folded, with cards to review inside: the Flashcards tab's own dot, by the count.</summary>
        public void ShowDue(bool due)
        {
            if (due && _due is null)
            {
                _due = new Border { Name = "Due", Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                _due.SetResourceReference(Border.BackgroundProperty, "AccentWarning");
                SetColumn(_due, 3);
                Content.Children.Add(_due);
            }
            if (_due is not null) _due.Visibility = due ? Visibility.Visible : Visibility.Collapsed;
        }

        public void ShowMarker(PageRow row)
        {
            var favorites = row.Kind == PageRowKind.FavoritesHeader;
            var plain = !favorites && row.GroupColor is null;
            GroupDot.Visibility = favorites || plain ? Visibility.Collapsed : Visibility.Visible;
            PlainDot.Visibility = plain ? Visibility.Visible : Visibility.Collapsed;
            Star.Visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
            if (GroupDot.Visibility != Visibility.Visible || row.GroupColor == _dotColor) return;
            // The group's colour, tuned to the surface under it (the tree's Tag, which follows the
            // theme): a binding, so a theme change retunes it.
            _dotColor = row.GroupColor;
            var dot = new MultiBinding { Converter = GroupAccents };
            dot.Bindings.Add(new Binding { Source = row.GroupColor });
            dot.Bindings.Add(new Binding(nameof(Tag)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(UserControl), 1) });
            GroupDot.SetBinding(Border.BackgroundProperty, dot);
        }
    }
}
