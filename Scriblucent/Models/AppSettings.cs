namespace Scriblucent.Models;

public class AppSettings
{
    public const string UnitSystemImperial = "Imperial";
    public const string UnitSystemMetric = "Metric";
    public const string UnitSystemSystem = "System";

    public string Language { get; set; } = Localization.LocalizationService.SystemLanguage;

    public string Theme { get; set; } = ThemeManager.SystemTheme;

    public bool CheckForUpdatesOnStartup { get; set; } = true;

    /// <summary>What the bell remembers.</summary>
    public BellState Bell { get; set; } = new();

    /// <summary>When everything was last saved into one file.</summary>
    public DateTime? LastBackupAt { get; set; }

    public bool LegacyMigrationConflictAcknowledged { get; set; }

    public string MeasurementUnitSystem { get; set; } = UnitSystemSystem;
    public string? NotePdfPaper { get; set; }
    public bool NotePdfLandscape { get; set; }

    // Null preserves the language's normal week layout for existing settings files.
    public DayOfWeek? CalendarFirstDayOfWeek { get; set; }

    public static DayOfWeek ResolveCalendarFirstDayOfWeek(DayOfWeek? preference)
        => preference is { } day && Enum.IsDefined(day)
            ? day : System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    public bool NoteNavigatorPinned { get; set; }
    public HashSet<Guid> ExpandedNotePages { get; set; } = new();
    /// <summary>The order of the pages panel's Favorites (pinned pages), as people arrange it.</summary>
    public List<Guid> FavoritePageOrder { get; set; } = new();
    /// <summary>Whether the pages panel's Favorites section is folded away.</summary>
    public bool FavoritesFolded { get; set; }
    /// <summary>The pages tree's folded groups (Guid.Empty: Ungrouped), kept as Notion keeps its sections.</summary>
    public HashSet<Guid>? FoldedPageGroups { get; set; }
    /// <summary>The pages panel's width, as people drag it (docked and floating alike).</summary>
    public double PagesPanelWidth { get; set; } = 272;
    /// <summary>The width of the note shown beside a card, a quiz or a map.</summary>
    public double NotePanelWidth { get; set; } = 400;
    /// <summary>The kind the side panel lists (an EditorDocumentKind name); null: notes.</summary>
    public string? PagesPanelKind { get; set; }
    /// <summary>How people left the side panel's other lists, by kind. Notes keep the settings above.</summary>
    public Dictionary<string, PagesPanelList>? PagesPanelLists { get; set; }

    public string NoteSortOptionKey { get; set; } = "last-modified-desc";
    public Dictionary<string, HashSet<Guid>> CollapsedDashboardGroups { get; set; } = new();

    /// <summary>
    /// When true, UI motion is minimized regardless of Windows accessibility settings.
    /// When false, Windows system animation preferences are respected.
    /// </summary>
    public bool ReduceAnimations { get; set; }
    public Scriblucent.Animations.MotionPreference? AnimationPreference { get; set; }

    public bool IsRecentSectionExpanded { get; set; } = true;

    public bool IsUngroupedSectionExpanded { get; set; } = true;

    public bool IsRecentSectionVisible { get; set; } = true;

    public bool IsGroupsSectionVisible { get; set; } = true;

    public bool IsUngroupedSectionVisible { get; set; } = true;

    public bool IsCalendarSectionExpanded { get; set; } = true;

    public bool IsCalendarSectionVisible { get; set; } = true;

    public bool IsFlashcardDashboardGroupsSectionVisible { get; set; } = true;

    public bool IsFlashcardDashboardUngroupedSectionVisible { get; set; } = true;

    public bool IsFlashcardDashboardUngroupedSectionExpanded { get; set; } = true;

    public bool IsFlashcardDashboardGroupsFirst { get; set; } = true;

    public bool IsMindMapDashboardGroupsSectionVisible { get; set; } = true;

    public bool IsMindMapDashboardUngroupedSectionVisible { get; set; } = true;

    public bool IsMindMapDashboardUngroupedSectionExpanded { get; set; } = true;

    public bool IsMindMapDashboardGroupsFirst { get; set; } = true;

    public bool IsQuizDashboardGroupsSectionVisible { get; set; } = true;

    public bool IsQuizDashboardUngroupedSectionVisible { get; set; } = true;

    public bool IsQuizDashboardUngroupedSectionExpanded { get; set; } = true;

    public bool IsQuizDashboardGroupsFirst { get; set; } = true;

    public bool IsCalendarFirst { get; set; } = true;

    public string MindMapSortOptionKey { get; set; } = "last-modified-desc";

    public string FlashcardSortOptionKey { get; set; } = "last-modified-desc";

    public string QuizSortOptionKey { get; set; } = "last-modified-desc";

    public int RecentItemsLimit { get; set; } = 20;

    /// <summary>Most-recent color picker choices as #RRGGBB hex (newest first).</summary>
    public List<string> RecentColors { get; set; } = new();

    /// <summary>User-created caption labels (OnlyOffice-style "Add label"), newest first.</summary>
    public List<string> CustomCaptionLabels { get; set; } = new();

    public bool IsGroupsFirst { get; set; } = true;

    public string PreferredFontFamily { get; set; } = "Calibri";

    public Dictionary<int, NoteHeadingStyle> HeadingStyles { get; set; } = [];
    internal NoteHeadingStyle Heading(int level) => HeadingStyles.GetValueOrDefault(level) ?? NoteHeadingStyle.Default(level);

    /// <summary>The text size and line spacing notes had by default before they each kept their own.
    /// Still what such notes show, so nothing chosen for new notes ever changes an old one.</summary>
    public double PreferredFontSize { get; set; } = 14;

    public bool IsEditorFontPanelOpen { get; set; } = true;

    public bool AutoFormatLists { get; set; } = true;
    /// <summary>Typed Markdown (# headings, > quotes, **bold**...) and the / menu in the web editor.</summary>
    public bool MarkdownShortcuts { get; set; } = true;
    /// <summary>Resting the pointer on the note window's left edge brings the pages out.</summary>
    public bool PagesPeekOnEdge { get; set; } = true;

    /// <summary>Master on/off switch for the note editor's spell checker - on by default, matching
    /// the app's own initial hardcoded behavior before this became a setting. Each note
    /// is checked in its own languages.</summary>
    public bool EnableSpellCheck { get; set; } = true;

    /// <summary>Master on/off switch for all local diagnostic/crash logging (crash log, AI
    /// parse-failure logs) - on by default so troubleshooting works out of the box, but a single
    /// switch to turn off entirely for users who don't want anything written to disk. Checked via
    /// DiagnosticLogging.IsEnabled rather than read directly.</summary>
    public bool EnableDiagnosticLogging { get; set; } = true;

    /// <summary>Dictionaries deleted by hand ("en_US"): not downloaded again by themselves.</summary>
    public List<string> SpellCheckUnwantedLanguages { get; set; } = new();

    /// <summary>Words added via the spell-check right-click menu's "Add to Dictionary" - excluded
    /// from misspelling checks app-wide regardless of which languages are enabled.</summary>
    public List<string> SpellCheckCustomWords { get; set; } = new();

    public double PreferredLineSpacing { get; set; } = 1.0;

    /// <summary>What new notes start with, once chosen in Settings.</summary>
    public double? NewNoteFontSize { get; set; }
    public double? NewNoteLineSpacing { get; set; }

    /// <summary>Until then, a default someone changed earlier stays theirs, and the rest start with
    /// text that reads easily.</summary>
    internal double StartingFontSize => NewNoteFontSize ?? (PreferredFontSize is > 0 and not 14 ? PreferredFontSize : 15);
    internal double StartingLineSpacing => NewNoteLineSpacing ?? (PreferredLineSpacing is > 0 and not 1 ? PreferredLineSpacing : 1.5);

    public double PreferredIndentSize { get; set; } = 48.0;

    /// <summary>What Ctrl+V does with formatted text. Keep formatting is Word's default.</summary>
    public EditorPasteMode DefaultPasteMode { get; set; } = EditorPasteMode.KeepFormatting;

    /// <summary>Which model makes the sets. The name in the file is from when it made flashcards only.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("FlashcardModelKey")]
    public string AiModelKey { get; set; } = string.Empty;

    /// <summary>Where the model runs: a graphics card's name (<see cref="Services.AI.GraphicsCard"/>), <see cref="Services.AI.AiComputer.Processor"/>, or "" for the best there is.</summary>
    public string AiRunsOn { get; set; } = string.Empty;

    /// <summary>Letters typed without their marks are put back in what AI reads; the note stays as it is.</summary>
    public bool RepairLettersForAi { get; set; } = true;

    /// <summary>Someone with the smaller model was told once that the bigger writes better in their language.</summary>
    public bool AiModelTipShown { get; set; }
    /// <summary>When false, Convert, model download, and AI chrome are hidden so the app is a
    /// classical notes-and-study editor. On by default. Existing generated sets are kept.</summary>
    public bool EnableAiFeatures { get; set; } = true;
    public bool EnableAiContentDiagnostics { get; set; } = false;
    public string? LastView { get; set; }

    public const int MinFlashcardFlipDelayMilliseconds = 100;
    public const int MaxFlashcardFlipDelayMilliseconds = 1000;
    public const int FlashcardFlipDelayStepMilliseconds = 100;
    public const int DefaultFlashcardFlipDelayMilliseconds = 400;

    public int FlashcardFlipDelayMilliseconds { get; set; } = DefaultFlashcardFlipDelayMilliseconds;

    public const int MinFlashcardAudioVolumePercent = 0;
    public const int MaxFlashcardAudioVolumePercent = 100;
    public const int DefaultFlashcardAudioVolumePercent = 100;

    /// <summary>A single, remembered playback volume for flashcard audio - not per-clip, so it's
    /// set once rather than fiddled with on every short clip you play.</summary>
    public int FlashcardAudioVolumePercent { get; set; } = DefaultFlashcardAudioVolumePercent;

    /// <summary>While studying, an answer is typed before its card is turned.</summary>
    public bool FlashcardTypeAnswers { get; set; }

    /// <summary>Which spaced-repetition engine schedules every flashcard set - a single collection-wide
    /// choice, matching Anki's own FSRS toggle ("shared by all presets", not per-deck).</summary>
    public SpacedRepetitionAlgorithm FlashcardSchedulingAlgorithm { get; set; } = SpacedRepetitionAlgorithm.Sm2;

    public static int NormalizeFlashcardFlipDelayMilliseconds(int milliseconds)
    {
        // 0 / missing JSON values must not clamp to Min — treat as default.
        if (milliseconds <= 0)
            return DefaultFlashcardFlipDelayMilliseconds;

        var clamped = Math.Clamp(milliseconds, MinFlashcardFlipDelayMilliseconds, MaxFlashcardFlipDelayMilliseconds);
        var steps = (int)Math.Round(clamped / (double)FlashcardFlipDelayStepMilliseconds);
        var snapped = steps * FlashcardFlipDelayStepMilliseconds;
        return Math.Clamp(snapped, MinFlashcardFlipDelayMilliseconds, MaxFlashcardFlipDelayMilliseconds);
    }

    // Activity Tracking
    public long TotalTimeSpentSeconds { get; set; } = 0;
    public long TotalWordsTyped { get; set; } = 0;
    public long TotalCharactersTyped { get; set; } = 0;
    public DateTime? LastActiveDate { get; set; }

    public const int MinRecentItemsLimit = 1;
    public const int MaxRecentItemsLimit = 50;
    public const int DefaultRecentItemsLimit = 20;

    public static string NormalizeMeasurementUnitSystem(string? unitSystem)
    {
        if (string.IsNullOrWhiteSpace(unitSystem) || string.Equals(unitSystem, UnitSystemSystem, StringComparison.OrdinalIgnoreCase))
            return UnitSystemSystem;
        return string.Equals(unitSystem, UnitSystemMetric, StringComparison.OrdinalIgnoreCase)
            ? UnitSystemMetric : UnitSystemImperial;
    }

    public static int NormalizeRecentItemsLimit(int limit)
        => Math.Clamp(limit, MinRecentItemsLimit, MaxRecentItemsLimit);
}

/// <summary>One of the side panel's lists as people left it.</summary>
public sealed class PagesPanelList
{
    /// <summary>Folded groups (Guid.Empty: Ungrouped).</summary>
    public HashSet<Guid> FoldedGroups { get; set; } = new();
    /// <summary>The order of its Favorites.</summary>
    public List<Guid> FavoriteOrder { get; set; } = new();
    public bool FavoritesFolded { get; set; }
}
