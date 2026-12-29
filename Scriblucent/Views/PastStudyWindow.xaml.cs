using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Views;

internal sealed record StudiedDayRow(string Day, string Studied, string Missed, PastDay Past) : OpenableRow
{
    public override bool CanOpen => true;
    public override IEnumerable<CardRow> Inside() => Past.Cards.Select(card => new StudiedCardRow(card.Card, card.Grade));
}

internal sealed record StudiedCardRow(FlashcardItem Card, FlashcardReviewGrade Grade) : CardRow
{
    public string Question => InOneLine(Card.Question) is { Length: > 0 } question ? question : LocalizationService.GetString("Untitled");
    public string Answer => InOneLine(Card.Answer);
    public string GradeName => LocalizationService.GetString("StudyGrade" + Grade);
    private static string InOneLine(string? text) => (text ?? "").ReplaceLineEndings(" ").Trim();
}

/// <summary>What was studied on each day and how it went, the latest first: a quiz's past attempts, for cards.</summary>
public partial class PastStudyWindow : Window
{
    private readonly OpenableRows _rows = [];

    internal PastStudyWindow(string subject, IReadOnlyList<StudyAnswer> answers, IEnumerable<(Guid Set, FlashcardItem Card)> cards)
    {
        InitializeComponent();
        WindowThemeService.Register(this);
        FeatureWindowBounds.Attach(this);
        Subject.Text = subject;
        Rows.ItemsSource = _rows;
        var days = FlashcardStatisticsCalculator.PastDays(answers, cards);
        Rows.Visibility = days.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = days.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _rows.Show(days.Select(Row));
    }

    private static StudiedDayRow Row(PastDay day)
    {
        var missed = day.Cards.Count(card => card.Grade == FlashcardReviewGrade.Again);
        return new((DateTime.Today - day.Date).Days switch { 0 => Text("PremiumToday"), 1 => Text("BellYesterday"), _ => LocalizationService.Day(day.Date) },
            LocalizationService.Count("StatisticsCards", day.Cards.Count), missed == 0 ? "" : string.Format(Text("PastStudyMissed"), missed), day);
    }

    private static string Text(string key) => LocalizationService.GetString(key);

    private void Row_Click(object sender, RoutedEventArgs e) => _rows.Toggle((OpenableRow)((FrameworkElement)sender).DataContext);
}
