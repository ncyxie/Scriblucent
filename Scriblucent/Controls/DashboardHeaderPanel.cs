using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>Keeps the shared icon toolbar aligned and bounds search to the available width. The news chip
/// takes what is left beside the buttons: only its icon once the name or the search field needs the room.</summary>
public sealed class DashboardHeaderPanel : Panel
{
    private static readonly DependencyPropertyKey SearchWidthKey = DependencyProperty.RegisterReadOnly(nameof(SearchWidth), typeof(double), typeof(DashboardHeaderPanel), new PropertyMetadata(FullSearch));
    public static readonly DependencyProperty SearchWidthProperty = SearchWidthKey.DependencyProperty;
    public double SearchWidth => (double)GetValue(SearchWidthProperty);
    private const double NewsGap = 12, NewsIcon = 40, FullSearch = 320;
    private double _brandWidth, _actionsWidth, _utilitiesWidth, _gap;
    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count != 4) return default;
        var brand = InternalChildren[0]; var actions = (Panel)InternalChildren[1];
        var utilityHost = (Border)InternalChildren[2]; var utilities = (Panel)utilityHost.Child;
        var unlimited = new Size(double.PositiveInfinity, 40);
        brand.Measure(unlimited);
        actions.Measure(unlimited);
        utilityHost.Measure(unlimited);
        // Open for as long as it takes any room: it is still visible for a moment after it has closed.
        var search = utilities.Children.OfType<LayoutRevealHost>().Where(host => host.DesiredSize.Width > 0).Select(host => host.Child as FrameworkElement).FirstOrDefault(field => field?.Visibility == Visibility.Visible);
        bool searchVisible = search is not null;
        // Everything beside the search field: it is what gives way, before the name does.
        double fixedUtilities = utilities.Children.OfType<FrameworkElement>().Where(child => child is not LayoutRevealHost).Sum(child => child.DesiredSize.Width)
            + utilityHost.Padding.Left + utilityHost.Padding.Right + (search?.Margin.Left + search?.Margin.Right ?? 0);
        double width = double.IsFinite(available.Width) ? available.Width : brand.DesiredSize.Width + actions.DesiredSize.Width + utilityHost.DesiredSize.Width + 20;
        _gap = actions.Visibility == Visibility.Collapsed ? 0 : 8;
        _actionsWidth = actions.DesiredSize.Width;
        var news = InternalChildren[3];
        news.Measure(new Size(Math.Max(NewsIcon, width - brand.DesiredSize.Width - _actionsWidth - fixedUtilities - _gap - 20 - NewsGap - (searchVisible ? FullSearch : 0)), 40));
        double taken = _actionsWidth + _gap + (news.DesiredSize.Width > 0 ? news.DesiredSize.Width + NewsGap : 0);
        double reserveSearch = searchVisible ? 100 : 0;
        _brandWidth = Math.Min(brand.DesiredSize.Width, Math.Max(0, width - taken - fixedUtilities - 20 - reserveSearch));
        double searchWidth = Math.Clamp(width - _brandWidth - taken - fixedUtilities - 20, 0, FullSearch);
        if (Math.Abs(SearchWidth - searchWidth) > .5) SetValue(SearchWidthKey, searchWidth);
        utilityHost.Measure(unlimited); _utilitiesWidth = utilityHost.DesiredSize.Width;
        _brandWidth = Math.Max(0, Math.Min(_brandWidth, width - taken - _utilitiesWidth - 12));
        brand.Measure(new Size(_brandWidth, 40));
        return new Size(width, Math.Max(40, Math.Max(actions.DesiredSize.Height, utilities.DesiredSize.Height)));
    }
    protected override Size ArrangeOverride(Size available)
    {
        if (InternalChildren.Count != 4) return available;
        InternalChildren[0].Arrange(new Rect(0, 0, _brandWidth, available.Height));
        double right = available.Width - _utilitiesWidth;
        InternalChildren[2].Arrange(new Rect(right, 0, _utilitiesWidth, available.Height));
        double left = Math.Max(_brandWidth, right - _gap - _actionsWidth);
        InternalChildren[1].Arrange(new Rect(left, 0, _actionsWidth, available.Height));
        var news = InternalChildren[3];
        news.Arrange(new Rect(Math.Max(_brandWidth, left - NewsGap - news.DesiredSize.Width), 0, news.DesiredSize.Width, available.Height));
        return available;
    }
}
