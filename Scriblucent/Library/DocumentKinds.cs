using Scriblucent.Icons;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>The resources of what a library's dashboard says; the page asks for them by these names.</summary>
internal sealed record DashboardWords(string Section, string ToggleSection, string Recent, string ToggleRecent, string New, string QuickAdd, string Import, string Empty)
{
    internal IEnumerable<(string Name, string Key)> All =>
    [
        (nameof(Section), Section), (nameof(ToggleSection), ToggleSection), (nameof(Recent), Recent), (nameof(ToggleRecent), ToggleRecent),
        (nameof(New), New), (nameof(QuickAdd), QuickAdd), (nameof(Import), Import), (nameof(Empty), Empty),
    ];
}

/// <summary>What the four kinds of document are called and look like, for everything that names or
/// draws one without opening it.</summary>
internal static class DocumentKinds
{
    /// <summary>In the order the app lists them.</summary>
    internal static readonly EditorDocumentKind[] All = [EditorDocumentKind.Note, EditorDocumentKind.Flashcards, EditorDocumentKind.MindMap, EditorDocumentKind.Quiz];

    internal static DashboardMotionScope Scope(this EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => DashboardMotionScope.Flashcards,
        EditorDocumentKind.Quiz => DashboardMotionScope.Quizzes,
        EditorDocumentKind.MindMap => DashboardMotionScope.MindMaps,
        _ => DashboardMotionScope.Notes
    };

    /// <summary>The kind's dashboard as the settings name it.</summary>
    internal static string Dashboard(this EditorDocumentKind kind) => kind.Scope().ToString();

    /// <summary>The kind of a dashboard's name; notes when it is none of them.</summary>
    internal static EditorDocumentKind OfDashboard(string? name) => All.FirstOrDefault(kind => string.Equals(kind.Dashboard(), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The resource of what the kind is called.</summary>
    internal static string NameKey(this EditorDocumentKind kind) => kind.Dashboard() + "Dashboard";

    internal static AppIconKind Icon(this EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => AppIconKind.Flashcards,
        EditorDocumentKind.Quiz => AppIconKind.Quizzes,
        EditorDocumentKind.MindMap => AppIconKind.MindMaps,
        _ => AppIconKind.Notes
    };

    /// <summary>What the dashboard of a kind that is in a library says.</summary>
    internal static DashboardWords Words(this EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => new("FlashcardGroupsDashboardTitle", "ToggleFlashcardDashboardSection", "RecentFlashcards", "ToggleRecentFlashcardsSection",
            "NewFlashcardsAction", "QuickAddFlashcards", "FlashcardImport", "FlashcardsEmptyDashboardTitle"),
        EditorDocumentKind.Quiz => new("QuizzesDashboardTitle", "ToggleQuizDashboardSection", "RecentQuizzes", "ToggleRecentQuizzesSection",
            "NewQuizAction", "QuickAddQuiz", "QuizImport", "QuizzesEmptyDashboardTitle"),
        EditorDocumentKind.MindMap => new("MindMapsDashboardTitle", "ToggleMindMapDashboardSection", "RecentMindMaps", "ToggleRecentMindMapsSection",
            "NewMindMapAction", "QuickAddMindMap", "MindMapImport", "MindMapsEmptyDashboardTitle"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>"New page", "New quiz"...: what a kind's New makes.</summary>
    internal static string NewKey(this EditorDocumentKind kind) => kind == EditorDocumentKind.Note ? "NewPage" : kind.Words().New;

    /// <summary>The kind a dashboard's motion is of.</summary>
    internal static EditorDocumentKind Kind(this DashboardMotionScope scope) => All.First(kind => kind.Scope() == scope);
}
