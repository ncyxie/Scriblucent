using System.Globalization;
using System.Windows;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

/// <summary>A document's details: what every kind has, then what is its own.</summary>
public partial class MainWindow
{
    /// <param name="owner">The window it was asked from.</param>
    internal void ShowItemInfo(ILibraryItem item, Window? owner)
    {
        var document = item.Document;
        (string Key, string Value)[] shared =
        [
            ("InfoLabelType", InfoText("InfoType" + item.Kind)), ("InfoLabelTitle", item.Title),
            ("InfoLabelCreated", FormatInfoDate(document.CreatedAt)), ("InfoLabelModified", FormatInfoDate(document.LastModified)),
            ("InfoLabelGroup", GroupNameFor(item.Kind, document.GroupId)), ("InfoLabelPinned", FormatInfoBool(document.IsPinned)),
            ("InfoLabelScheduled", FormatScheduleInfo(document.Schedules)), ("InfoLabelTags", FormatInfoTags(document.Tags)),
        ];
        List<(string Key, string Value)> own = [.. OwnInfo(item)];
        if (item is not NoteCardViewModel) own.Add(("InfoLabelSourceNote", GetSourceNoteInfoTitle(document.SourceNoteId)));
        if (AiFeatureGate.IsEnabled && !string.IsNullOrWhiteSpace(document.AiModelDisplayName)) own.Add(("InfoLabelGeneratedWith", AiModel.NameOf(document.AiModelDisplayName)));
        own.Add(("InfoLabelId", document.Id.ToString()));
        static IEnumerable<(string, string)> Named(IEnumerable<(string Key, string Value)> rows) => rows.Select(row => (InfoText(row.Key), row.Value));
        new ItemInfoDialog($"{item.Title} - {InfoText("Info")}", Named(shared), Named(own)) { Owner = owner ?? this }.ShowDialog();
    }

    private static (string Key, string Value)[] OwnInfo(ILibraryItem item)
    {
        static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
        switch (item)
        {
            case NoteCardViewModel { Document: var note } card:
                var content = card.Content ?? string.Empty;
                return [("InfoLabelWords", Number(CountWords(content))), ("InfoLabelCharacters", Number(content.Length)), ("InfoLabelEditHistory", Number(note.EditHistory?.Count ?? 0)),
                    ("InfoLabelFont", $"{note.FontFamily}, {note.FontSize.ToString("0.#", CultureInfo.CurrentCulture)}")];
            case FlashcardSetViewModel { Document: var deck } set:
                var cards = deck.Cards ?? [];
                return [("InfoLabelCards", Number(set.Count)), ("InfoLabelSets", Number(set.SetCount)),
                    ("InfoLabelKnownCards", Number(cards.Count(card => card.IsKnown))), ("InfoLabelUnknownCards", Number(cards.Count(card => card.IsUnknown))),
                    ("InfoLabelCategories", Number(cards.Select(card => card.Category?.Trim()).Where(category => !string.IsNullOrWhiteSpace(category)).Distinct(StringComparer.CurrentCultureIgnoreCase).Count()))];
            case QuizViewModel { Document: var quiz }:
                var attempts = quiz.Attempts ?? [];
                return [("InfoLabelQuestions", Number(item.Count)), ("InfoLabelPassingScore", $"{Number(quiz.PassingScorePercent)}%"), ("InfoLabelTimeLimit", FormatTimeLimit(quiz.TimeLimitSeconds)),
                    ("InfoLabelAttempts", Number(attempts.Count)), ("InfoLabelBestScore", FormatBestQuizScore(attempts))];
            case MindMapViewModel { Document: var map }:
                return [("InfoLabelNodes", Number(item.Count)), ("InfoLabelBranches", Number(map.Root?.Children?.Count ?? 0)), ("InfoLabelLayout", FormatMindMapLayout(map.LayoutMode)),
                    ("InfoLabelManualPositioning", FormatInfoBool(map.UseManualPositions))];
            default: return [];
        }
    }

    private static string FormatInfoDate(DateTime value) => value == default ? InfoText("InfoUnknown") : LocalizationService.When(value);

    private static string FormatInfoBool(bool value) => value ? InfoText("InfoYes") : InfoText("InfoNo");

    private static string FormatOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? InfoText("InfoNone") : value.Trim();
    }

    private static string FormatInfoTags(IEnumerable<string>? tags)
    {
        var cleaned = tags?
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToList() ?? new List<string>();

        return cleaned.Count == 0 ? InfoText("InfoNone") : string.Join(", ", cleaned);
    }

    private static string FormatScheduleInfo(IEnumerable<NoteScheduleEntry>? schedules)
    {
        var ordered = schedules?
            .OrderBy(schedule => schedule.ScheduledAt)
            .ToList() ?? new List<NoteScheduleEntry>();

        if (ordered.Count == 0)
            return InfoText("InfoNo");

        var now = DateTime.Now;
        var upcoming = ordered.FirstOrDefault(schedule => schedule.ScheduledAt >= now);
        var selected = upcoming ?? ordered[^1];
        var formatKey = upcoming is null ? "InfoScheduleLatestFormat" : "InfoScheduleNextFormat";
        return string.Format(
            CultureInfo.CurrentCulture,
            InfoText(formatKey),
            ordered.Count.ToString(CultureInfo.CurrentCulture),
            FormatInfoDate(selected.ScheduledAt));
    }

    private string GroupNameFor(EditorDocumentKind kind, Guid? groupId) => !groupId.HasValue ? InfoText("InfoUngrouped")
        : DataContext is MainViewModel vm ? vm.LibraryOf(kind).NameOfGroup(groupId.Value) : InfoText("InfoLabelGroup");

    private string GetSourceNoteInfoTitle(Guid? sourceNoteId)
    {
        if (!sourceNoteId.HasValue)
            return InfoText("InfoNone");

        if (DataContext is MainViewModel vm)
        {
            var note = vm.Notes.Find(sourceNoteId.Value);
            if (note != null && !string.IsNullOrWhiteSpace(note.Title))
                return note.Title;
        }

        return sourceNoteId.Value.ToString();
    }

    private static string FormatMindMapLayout(string? layoutMode)
    {
        return layoutMode switch
        {
            "BalancedTree" => LocalizationService.GetString("MindMapLayoutBalancedTree"),
            "RightTree" => LocalizationService.GetString("MindMapLayoutRightTree"),
            "LeftTree" => LocalizationService.GetString("MindMapLayoutLeftTree"),
            "TopDown" => LocalizationService.GetString("MindMapLayoutTopDown"),
            "Downward" => LocalizationService.GetString("MindMapLayoutDownward"),
            "Radial" => LocalizationService.GetString("MindMapLayoutRadial"),
            _ => FormatOptional(layoutMode)
        };
    }

    private static string FormatTimeLimit(int? seconds)
    {
        if (!seconds.HasValue || seconds.Value <= 0)
            return InfoText("InfoNoLimit");

        var duration = TimeSpan.FromSeconds(seconds.Value);
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture)
            : duration.ToString(@"m\:ss", CultureInfo.CurrentCulture);
    }

    private static string FormatBestQuizScore(IReadOnlyCollection<QuizAttempt> attempts)
    {
        if (!attempts.Any(attempt => attempt.Graded > 0))
            return InfoText("InfoNone");

        var best = attempts.Max(attempt => attempt.Percentage);
        return $"{best.ToString("0.#", CultureInfo.CurrentCulture)}%";
    }

    private static int CountWords(string text)
    {
        return string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static string InfoText(string key) => LocalizationService.GetString(key);
}
