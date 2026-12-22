using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Scriblucent.Icons;

namespace Scriblucent.Controls.Dashboard;

public partial class EmptyDashboardPanel : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Scriblucent.Controls.GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Group);

    public static readonly DependencyProperty PromptProperty =
        DependencyProperty.Register(
            nameof(Prompt),
            typeof(string),
            typeof(EmptyDashboardPanel),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ButtonContentProperty =
        DependencyProperty.Register(
            nameof(ButtonContent),
            typeof(object),
            typeof(EmptyDashboardPanel));

    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(
            nameof(Command),
            typeof(ICommand),
            typeof(EmptyDashboardPanel));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(
            nameof(Description), typeof(string), typeof(EmptyDashboardPanel), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IconKindProperty =
        DependencyProperty.Register(
            nameof(IconKind),
            typeof(AppIconKind),
            typeof(EmptyDashboardPanel),
            new PropertyMetadata(AppIconKind.None, OnIconKindChanged));

    public static readonly RoutedEvent ClickEvent =
        EventManager.RegisterRoutedEvent(
            nameof(Click),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(EmptyDashboardPanel));

    public EmptyDashboardPanel()
    {
        InitializeComponent();
        PromptText.SetBinding(IllustratedStateHeading.TextProperty, new Binding(nameof(Prompt)) { Source = this });
        DescriptionText.SetBinding(TextBlock.TextProperty, new Binding(nameof(Description)) { Source = this });
        PrimaryButton.SetBinding(ContentControl.ContentProperty, new Binding(nameof(ButtonContent)) { Source = this });
        PrimaryButton.SetBinding(Button.CommandProperty, new Binding(nameof(Command)) { Source = this });
        ApplyIconKind();
    }

    public string Prompt
    {
        get => (string)GetValue(PromptProperty);
        set => SetValue(PromptProperty, value);
    }

    public object? ButtonContent
    {
        get => GetValue(ButtonContentProperty);
        set => SetValue(ButtonContentProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public AppIconKind IconKind
    {
        get => (AppIconKind)GetValue(IconKindProperty);
        set => SetValue(IconKindProperty, value);
    }

    public event RoutedEventHandler Click
    {
        add => AddHandler(ClickEvent, value);
        remove => RemoveHandler(ClickEvent, value);
    }

    private static void OnIconKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyDashboardPanel panel)
            panel.ApplyIconKind();
    }

    private void ApplyIconKind()
    {
        if (GlyphChip is null) return;
        GlyphChip.Children.Clear();
        if (IconKind != AppIconKind.None) GlyphChip.Children.Add(new EmptyDashboardIllustration(IconKind));
        GlyphChip.Visibility = IconKind == AppIconKind.None ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void PlayIllustration()
    {
        if (GlyphChip.Children.OfType<EmptyDashboardIllustration>().FirstOrDefault() is { } illustration)
            illustration.Play();
    }

    private void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        RaiseEvent(new RoutedEventArgs(ClickEvent, this));
    }
}
