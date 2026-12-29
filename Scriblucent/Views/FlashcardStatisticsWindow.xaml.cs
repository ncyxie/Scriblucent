using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Views;

internal sealed record StatisticsDay(DateTime Date, string Name, string Number, double Height, string Tip, bool IsToday);
internal sealed record StatisticsLevel(CardMaturity Maturity, string Name, int Count, string Meaning);
internal sealed record StatisticsFigure(string Number, string Words, string Meaning);
internal sealed record StatisticsLately(IReadOnlyList<StatisticsFigure> Figures, IReadOnlyList<StatisticsDay> Days);
internal sealed record StatisticsSummary(StatisticsLately? Lately, int Today, string TodayWords, string TodayDetail, bool CanStudy, IReadOnlyList<StatisticsDay> Days,
    int Mature, int Learning, int New, IReadOnlyList<StatisticsLevel> Levels);
internal sealed record StatisticsCard(FlashcardItem Card, string Question, CardMaturity Maturity, string LevelName, string Due, bool IsHard) : CardRow
{
    public bool IsMissed => IsHard && Card.IsUnknown;
}
internal sealed record StatisticsSet(FlashcardSetViewModel Set, string Title, string Known, string Today, FlashcardStatisticsSnapshot Figures) : CardRow;

/// <summary>A heading and the rows it holds; folding it takes them out of the list.</summary>
internal sealed class StatisticsSection(string title, IReadOnlyList<object> rows, Action changed)
{
    private bool _isOpen = true;
    public string Title { get; } = title;
    public IReadOnlyList<object> Rows { get; } = rows;
    public bool IsOpen { get => _isOpen; set { if (_isOpen == value) return; _isOpen = value; changed(); } }
}

/// <summary>What there is to study and how well it is known: of one document of flashcards, with its
/// cards, or of all of them, with a row for each.</summary>
public partial class FlashcardStatisticsWindow : Window
{
    private const int MostHard = 5;
    private const double ColumnHeight = 112;

    private readonly MainViewModel? _all;
    private readonly FlashcardsPreviewWindow? _editor;
    private readonly Func<FlashcardSetDocument>? _document;
    private readonly BulkObservableCollection<object> _rows = [];
    private StatisticsSummary? _summary;
    private StatisticsSection[] _sections = [];

    /// <summary>Of every set there is.</summary>
    public FlashcardStatisticsWindow(MainViewModel mainViewModel) : this()
    {
        _all = mainViewModel;
        Subject.Text = LocalizationService.GetString("PremiumAllFlashcardSets");
        Fill();
    }

    /// <summary>Of the document an editor has open, as it stands there. The editor studies it, opens
    /// its cards and clears its progress.</summary>
    internal FlashcardStatisticsWindow(FlashcardsPreviewWindow editor, Func<FlashcardSetDocument> document, int cardSet) : this()
    {
        _editor = editor;
        _document = document;
        var now = document();
        Subject.Text = now.Title;
        var sets = now.Cards.Select(card => Math.Max(1, card.SetIndex)).Distinct().Order().ToArray();
        if (sets.Length > 1)
        {
            var choices = new List<KeyValuePair<int, string>> { new(0, LocalizationService.GetString("StatisticsAllCardSets")) };
            choices.AddRange(sets.Select(set => new KeyValuePair<int, string>(set, now.SetNames.GetValueOrDefault(set) is { Length: > 0 } name
                ? name : string.Format(LocalizationService.GetString("WorkspaceHistorySet"), set))));
            CardSets.ItemsSource = choices;
            CardSets.SelectedIndex = Math.Max(0, choices.FindIndex(choice => choice.Key == cardSet));
            CardSets.Visibility = Visibility.Visible;
        }
        Fill();
    }

    private FlashcardStatisticsWindow()
    {
        InitializeComponent();
        WindowThemeService.Register(this);
        FeatureWindowBounds.Attach(this);
        Rows.ItemsSource = _rows;
    }

    private int CardSet => CardSets.SelectedItem is KeyValuePair<int, string> choice ? choice.Key : 0;
    private static string Text(string key) => LocalizationService.GetString(key);

    private void Fill()
    {
        var now = DateTime.Now;
        var figures = _all is not null ? AllSets(_all, now) : OneDocument(_document!(), now);
        var studied = FlashcardStatisticsCalculator.Studied(Answers(), now);
        _summary = figures.Total == 0 ? null : Summary(figures, studied);
        Rows.Visibility = figures.Total == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = figures.Total == 0 ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.IsEnabled = figures.New < figures.Total || studied is not null;
        ShowRows();
    }

    /// <summary>The answers given in what is shown: everywhere, in this document, or to one set of its cards.</summary>
    private IReadOnlyList<StudyAnswer> Answers()
    {
        if (_all is not null) return _all.StudyLog.Answers();
        if (_editor?.Log is not { } log) return [];
        var answers = log.Answers.Answers(log.Set);
        if (CardSet is not (> 0 and var set)) return answers;
        var cards = _document!().Cards.Where(card => Math.Max(1, card.SetIndex) == set).Select(card => card.Id).ToHashSet();
        return [.. answers.Where(answer => cards.Contains(answer.Card))];
    }

    private FlashcardStatisticsSnapshot AllSets(MainViewModel all, DateTime now)
    {
        var sets = all.FlashcardSets.Items.Where(set => set.Document.Cards.Count > 0).Select(set =>
        {
            var figures = FlashcardStatisticsCalculator.Calculate(set.Document.Cards, now);
            return new StatisticsSet(set, set.Title, string.Format(Text("StatisticsKnownOf"), figures.Mature, figures.Total),
                figures.Today == 0 ? Text("StatisticsNothingToday") : string.Format(Text("StatisticsSetToday"), figures.Today), figures);
        }).OrderByDescending(set => set.Figures.Today).ThenBy(set => set.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _sections = [new(Text("StatisticsSets"), CardRow.Join(sets), ShowRows)];
        return FlashcardStatisticsCalculator.Calculate(sets.SelectMany(set => set.Set.Document.Cards), now);
    }

    private FlashcardStatisticsSnapshot OneDocument(FlashcardSetDocument document, DateTime now)
    {
        var set = CardSet;
        var cards = document.Cards.Where(card => set == 0 || Math.Max(1, card.SetIndex) == set).ToArray();
        StatisticsCard Row(FlashcardItem card, bool hard)
        {
            var maturity = FlashcardStatisticsCalculator.ClassifyMaturity(card.DueDate, card.LastReviewedAt);
            var question = card.Question.ReplaceLineEndings(" ").Trim();
            return new(card, question.Length > 0 ? question : Text("Untitled"), maturity, Level(maturity), Due(card, now.Date), hard);
        }
        var hardest = FlashcardStatisticsCalculator.Hardest(cards, AppSettingsService.Load().FlashcardSchedulingAlgorithm, MostHard);
        _sections = [new(Text("StatisticsHardest"), CardRow.Join(hardest.Select(card => Row(card, true))), ShowRows),
            new(Text("StatisticsAllCards"), CardRow.Join(cards.Select(card => Row(card, false))), ShowRows)];
        return FlashcardStatisticsCalculator.Calculate(cards, now);
    }

    private void ShowRows() => _rows.ReplaceAll(_summary is null ? []
        : [_summary, .. _sections.Where(section => section.Rows.Count > 0).SelectMany(section => section.IsOpen ? section.Rows.Prepend(section) : [section])]);

    /// <summary>Days as columns. Two numbers tell the scale: today's, and the busiest other day's.</summary>
    private static StatisticsDay[] Columns(IReadOnlyList<(DateTime Date, int Count, string More)> days)
    {
        var today = DateTime.Today;
        var most = days.Max(day => day.Count);
        var busiest = days.Where(day => day.Date != today).MaxBy(day => day.Count).Date;
        return [.. days.Select(day => new StatisticsDay(day.Date,
            day.Date == today ? Text("PremiumToday") : day.Date.ToString("ddd", CultureInfo.CurrentCulture),
            day.Count > 0 && (day.Date == today || day.Date == busiest) ? day.Count.ToString(CultureInfo.CurrentCulture) : string.Empty,
            day.Count == 0 ? 0 : Math.Max(4, ColumnHeight * day.Count / most),
            $"{day.Date.ToString("dddd, d MMMM", CultureInfo.CurrentCulture)} · {LocalizationService.Count("StatisticsCards", day.Count)}{day.More}", day.Date == today))];
    }

    private static StatisticsLately? Lately(StudiedSnapshot? studied)
    {
        if (studied is null) return null;
        string Remembered(int? percent) => string.Format(CultureInfo.CurrentCulture, Text("StudyPercent"), percent);
        return new([new(studied.Streak.ToString(CultureInfo.CurrentCulture), LocalizationService.Count("StudyStreak", studied.Streak), string.Format(Text("StudyLongest"), studied.LongestStreak)),
            new(studied.CardsADay.ToString(CultureInfo.CurrentCulture), LocalizationService.Count("StudyCardsADay", studied.CardsADay), Text("StudyCardsADayMeaning")),
            new(studied.RememberedPercent is { } percent ? Remembered(percent) : "–", Text("StudyRemembered"), Text(studied.Repeated > 0 ? "StudyRememberedMeaning" : "StudyNothingRepeated"))],
            Columns([.. studied.Days.Select(day => (day.Date, day.Cards, StudiedSnapshot.Percent(day.Remembered, day.Repeated) is { } share
                ? $" · {Remembered(share)} {Text("StudyRemembered")}" : string.Empty))]));
    }

    private StatisticsSummary Summary(FlashcardStatisticsSnapshot figures, StudiedSnapshot? studied)
    {
        var days = Columns([.. figures.Forecast.Select(day => (day.Date, day.Count, string.Empty))]);
        return new(Lately(studied), figures.Today, LocalizationService.Count("StatisticsToStudyToday", figures.Today),
            figures.Today == 0 ? Text("StatisticsDoneToday") : string.Format(Text("StatisticsRepeatAndNew"), figures.Repeat, figures.Today - figures.Repeat),
            _editor is not null && figures.Today > 0, days, figures.Mature, figures.Learning, figures.New,
            [new(CardMaturity.Mature, Level(CardMaturity.Mature), figures.Mature, Text("StatisticsWellKnownMeaning")),
             new(CardMaturity.Learning, Level(CardMaturity.Learning), figures.Learning, Text("StatisticsLearningMeaning")),
             new(CardMaturity.New, Level(CardMaturity.New), figures.New, Text("StatisticsNewMeaning"))]);
    }

    private static string Level(CardMaturity maturity) => Text("FlashcardStatus" + maturity);

    private static string Due(FlashcardItem card, DateTime today)
    {
        if (card.LastReviewedAt is null || card.DueDate is not { } due) return string.Empty;
        return (due.Date - today).Days switch
        {
            <= 0 => Text("PremiumToday"),
            1 => Text("PremiumTomorrow"),
            < 7 => due.ToString("ddd d", CultureInfo.CurrentCulture),
            _ => due.ToString(due.Year == today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture)
        };
    }

    private void CardSets_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) Fill(); }

    private void Study_Click(object sender, RoutedEventArgs e)
    {
        // Of all the card sets, the first that has something to study today.
        var now = DateTime.Now;
        var set = CardSet > 0 ? CardSet : _document!().Cards.Where(card => FlashcardStatisticsCalculator.IsDueOrOverdue(card.DueDate, now)).Min(card => Math.Max(1, card.SetIndex));
        Close();
        _editor!.StudySet(set);
    }

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not StatisticsCard row) return;
        _editor!.EditCard(row.Card.Id, this);
        Fill();
    }

    private void Set_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not StatisticsSet row) return;
        var main = Owner as MainWindow;
        Close();
        main?.OpenDashboardItem(row.Set);
    }

    private void PastStudy_Click(object sender, RoutedEventArgs e)
    {
        var cards = _all is not null ? _all.FlashcardSets.Items.SelectMany(set => set.Document.Cards.Select(card => (set.Document.Id, card)))
            : _document!().Cards.Select(card => (_editor?.Log?.Set ?? default, card));
        new PastStudyWindow(Subject.Text, Answers(), cards) { Owner = this }.ShowDialog();
    }

    private void More_Click(object sender, RoutedEventArgs e) => new MoreMenu()
        .Add(AppIconKind.Clear, _all is null ? "StatisticsClear" : "StatisticsClearAll", Clear, danger: true).Open(MoreButton);

    private void Clear()
    {
        if (!ModernDialog.ConfirmDanger(this, Text(_all is null ? "StatisticsClearTitle" : "StatisticsClearAllTitle"),
                Text(_all is null ? "StatisticsClearMessage" : "StatisticsClearAllMessage"), Text("StatisticsClearButton"))) return;
        if (_all is null) { _editor!.ClearProgress(); _editor.Log?.Answers.Clear(_editor.Log.Value.Set); }
        else { ClearAllProgress(_all); _all.StudyLog.Clear(); }
        Fill();
    }

    internal static void ClearAllProgress(MainViewModel all)
    {
        foreach (var set in all.FlashcardSets.Items)
        {
            FlashcardStatisticsCalculator.ClearProgress(set.Document);
            set.NotifyChanged();
        }
        all.FlashcardSets.Save();
    }
}
