using Scriblucent.Icons;
using Scriblucent.Services;

namespace Scriblucent.Library;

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
}
