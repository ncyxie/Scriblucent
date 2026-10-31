using Microsoft.Win32;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using WeCantSpell.Hunspell;

namespace Scriblucent
{
    public partial class NoteEditorWindow : Window, Scriblucent.Services.IHostedDocumentEditor
    {
        private bool _isHostedInTab;
        // Last search/replace state for Find Next / Replace functionality
        private string? _lastSearchQuery = null;
        private string? _lastReplacementText = null;
        private bool _lastFindMatchCase;
        private bool _lastFindWholeWord;
        private bool _lastFindWrapAround = true;
        private bool _findBarOpen;
        private DispatcherTimer? _findHighlightDebounceTimer;

        private bool _isSpellCheckEnabled;
        // "Ignore" (Word-style) is session-only, unlike "Add to Dictionary" which persists to
        // AppSettings.SpellCheckCustomWords - resets the next time this note is opened.
        private readonly HashSet<string> _sessionIgnoredWords = new(StringComparer.OrdinalIgnoreCase);

        // Auto-save fields
        public event Action<NoteDocument>? DocumentAutoSaved;
        public event Action<NoteEditorWindow>? CloseRequested;
        public static event EventHandler? AiGenerationStateChanged;
        private static int _activeAiGenerationCount;
        private System.Threading.Timer? _autoSaveTimer;
        private bool _isAutoSaveEnabled = true;
        private int _autoSaveIntervalMs = 30000; // 30 seconds (default)
        private DateTime _lastAutoSaveTime = DateTime.MinValue;
        private string _lastSavedSnapshot = string.Empty;
        private NoteDocument? _currentDocument;
        private bool _aiReviewNoticeDismissedWithoutDocument;
        private bool _isInsertingPicture;
        private const int MaxEditHistoryEntries = 100;

        // Share one serialized worker adapter across editor tabs.
        private readonly ITextGenerationBackend _aiBackend = AiBackendHost.Shared;
        private FlashcardConversionService _flashcardConversionService = null!;
        private MindMapConversionService _mindMapConversionService = null!;
        private QuizConversionService _quizConversionService = null!;
        private StudyPlanCoordinator _studyPlanCoordinator = null!;
        private bool _isDisposed;
        private bool _isConvertingToFlashcards;
        private CancellationTokenSource? _flashcardConversionCancellationSource;
        private bool _isConvertingToMindMap;
        private CancellationTokenSource? _mindMapConversionCancellationSource;
        private bool _isConvertingToTest;
        private CancellationTokenSource? _testConversionCancellationSource;
        private bool _isSyncingFontSelectors;
        private bool _isLoadingDocument;
        private bool _allowCloseWithoutPrompt;
        private bool _isFontPanelOpen;
        private bool _isTagsPanelOpen;
        private bool _lastSavedTagsPanelOpen;
        private bool _isSyncingLineSpacingSelector;
        private bool _isSyncingIndentSizeSelector;
        private readonly Dictionary<string, ComboBoxItem> _fontFamilyItemsByName =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ComboBoxItem> _fontSizeItemsByContent =
            new(StringComparer.Ordinal);
        private string? _lastFontButtonTooltip;
        private double _lineSpacingMultiplier = 1.0;
        private double _indentSize = DefaultIndentSize;
        private string _measurementUnitSystem = AppSettings.UnitSystemImperial;
        private const string DefaultEditorFontFamily = "Calibri";
        // Symbol (not Emoji): WPF renders these as classic monochrome glyphs, which stay
        // sharp and match the UI chrome better than color emoji bitmaps.
        private const string EditorSymbolFontFallback = "Segoe UI Symbol";
        private long _editorChangeVersion;
        private long _lastSavedEditorChangeVersion;
        private const double DefaultIndentSize = 48.0;
        private const double MinimumIndentSize = 24.0;
        private const double MaximumIndentSize = 144.0;
        private const double DipsPerInch = 96.0;
        private const double CentimetersPerInch = 2.54;
        private const int MaximumInsertedIndentSpaces = 96;
        private const double StatusIndicatorExpandedHeight = 24;
        private INotifyPropertyChanged? _editorSettingsSource;
        private static readonly double[] WordFontSizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];
        private static readonly double[] WordIndentSizes = [24, 48, 72, 96, 120, 144];
        private static readonly string[] PreferredFontFamilyOptions =
        [
            "Calibri",
            "Aptos",
            "Segoe UI",
            "Arial",
            "Times New Roman",
            "Verdana",
            "Tahoma",
            "Georgia",
            "Trebuchet MS",
            "Cambria",
            "Garamond",
            "Consolas",
            "Courier New"
        ];

        public static bool IsAiGenerationInProgress => _activeAiGenerationCount > 0;

        public NoteEditorWindow()
        {
            OpeningStage?.Invoke("native constructor");
            InitializeComponent();
            OpeningStage?.Invoke("native XAML ready");
            FontButton.ToolTipOpening += FontButton_ToolTipOpening;
            var groundedQuestionPlanner = new GroundedQuestionPlanner();
            _flashcardConversionService = new FlashcardConversionService(_aiBackend, groundedQuestionPlanner);
            _mindMapConversionService = new MindMapConversionService(_aiBackend);
            _quizConversionService = new QuizConversionService(_aiBackend, groundedQuestionPlanner);
            _studyPlanCoordinator = new StudyPlanCoordinator(_aiBackend);
            // Note editors are hosted inside EditorWorkspaceWindow (never shown as their own
            // window). Do not attach ShellWindowChrome here — that would nest a second caption.
            InitializeEditorFormattingOptions();
            OpeningStage?.Invoke("formatting choices ready");
            InitializeEditorUiPreferences();
            OpeningStage?.Invoke("preferences ready");
            InitializeAutoSave();
            UpdateCounter();
            UpdateOnlineSearchAvailability();
            DataContextChanged += NoteEditorWindow_DataContextChanged;
            AttachEditorSettingsSource(DataContext as INotifyPropertyChanged);
            AiGenerationStateChanged += NoteEditorWindow_AiGenerationStateChanged;
            ApplyEditorTextLayout();
            UpdateEditorToolButtonStates();
            InitializeListToolbar();
            RootGrid.PreviewKeyDown += RootGrid_PreviewKeyDown;
            Loaded += NoteEditorWindow_Loaded;
            RootGrid.Loaded += NoteEditorWindow_Loaded;
            AiFeatureGate.Changed += NoteEditorWindow_AiFeatureGateChanged;
            ApplyAiConvertVisibility();

            ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
            OpeningStage?.Invoke("native constructor ready");
        }

        private void InitializeEditorUiPreferences()
        {
            var settings = AppSettingsService.Load();
            _measurementUnitSystem = MeasurementUnitService.Resolve(settings.MeasurementUnitSystem);
            _isWordWrapEnabled = settings.IsEditorWordWrapEnabled;
            ApplySpellCheckPreference(settings.EnableSpellCheck);
            _lineSpacingMultiplier = NormalizeLineSpacingMultiplier(settings.PreferredLineSpacing);
            _indentSize = NormalizeIndentSize(settings.PreferredIndentSize);
            PopulateIndentSizeOptions();
            SyncLineSpacingSelectorFromPreference();
            SyncIndentSizeSelectorFromPreference();
            SetFontPanelOpen(settings.IsEditorFontPanelOpen, animate: false, persist: false);
            SetTagsPanelOpen(false, animate: false, persist: false);
            _lastSavedTagsPanelOpen = _isTagsPanelOpen;
        }

        private void NoteEditorWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            AttachEditorSettingsSource(e.NewValue as INotifyPropertyChanged);
            ApplyEditorTextLayout();
        }

        private void AttachEditorSettingsSource(INotifyPropertyChanged? source)
        {
            if (ReferenceEquals(_editorSettingsSource, source))
                return;

            if (_editorSettingsSource != null)
                _editorSettingsSource.PropertyChanged -= EditorSettingsSource_PropertyChanged;

            _editorSettingsSource = source;

            if (_editorSettingsSource != null)
                _editorSettingsSource.PropertyChanged += EditorSettingsSource_PropertyChanged;
        }

        private void EditorSettingsSource_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName)
                && !string.Equals(e.PropertyName, nameof(MainViewModel.EnableScrollbar), StringComparison.Ordinal)
                && !string.Equals(e.PropertyName, nameof(MainViewModel.EnableVerticalScrollbar), StringComparison.Ordinal)
                && !string.Equals(e.PropertyName, nameof(MainViewModel.EnableHorizontalScrollbar), StringComparison.Ordinal))
            {
                return;
            }

            Dispatcher.Invoke(ApplyEditorTextLayout);
        }

        private (bool Vertical, bool Horizontal) ResolveEditorScrollbarSettings()
        {
            if (DataContext is MainViewModel mainViewModel)
            {
                return (
                    mainViewModel.EnableScrollbar && mainViewModel.EnableVerticalScrollbar,
                    mainViewModel.EnableScrollbar && mainViewModel.EnableHorizontalScrollbar);
            }

            var settings = AppSettingsService.Load();
            return (
                settings.EnableScrollbar && settings.EnableVerticalScrollbar,
                settings.EnableScrollbar && settings.EnableHorizontalScrollbar);
        }

        private void UpdateEditorToolButtonStates()
        {
            var horizontalScrollbarAvailable = ResolveEditorScrollbarSettings().Horizontal;
            SetEditorToolButtonActive(WordWrapButton, _isWordWrapEnabled || !horizontalScrollbarAvailable);
            SetEditorToolButtonActive(FontButton, _isFontPanelOpen);
            SetEditorToolButtonActive(SearchButton, _findBarOpen);
            SetEditorToolButtonActive(TagsPanelToggleButton, _isTagsPanelOpen);
            SetEditorToolButtonActive(ZoomMenuButton, Math.Abs(_zoomLevel - 1.0) > 0.0001);
        }

        private static void SetEditorToolButtonActive(Button button, bool isActive)
        {
            if (isActive)
            {
                button.SetResourceReference(Control.BackgroundProperty, "EditorToolActiveBackground");
                button.SetResourceReference(Control.BorderBrushProperty, "EditorToolActiveBorder");
                button.SetResourceReference(Control.ForegroundProperty, "EditorToolActiveForeground");
                button.BorderThickness = new Thickness(2);
                return;
            }

            button.SetResourceReference(Control.BackgroundProperty, "IconButtonBackground");
            button.BorderBrush = Brushes.Transparent;
            button.SetResourceReference(Control.ForegroundProperty, "IconButtonForeground");
            button.BorderThickness = new Thickness(0);
        }

        public void EnableTabMode()
        {
            _isHostedInTab = true;

            // In standalone mode the window-level Loaded trigger animates RootGrid from Opacity=0.
            // When hosted inside tabs, the window is never shown, so force visible state here.
            if (RootGrid != null)
            {
                UiMotion.Stop(RootGrid);
                UiMotion.Clear(RootGrid, UIElement.OpacityProperty);
                RootGrid.Opacity = 1;
                UiMotion.EnsureTranslate(RootGrid).Y = 0;
            }
        }

        public void ApplyMeasurementUnitSystemPreference(string unitSystem)
        {
            var normalized = MeasurementUnitService.Resolve(unitSystem);
            if (string.Equals(_measurementUnitSystem, normalized, StringComparison.Ordinal))
                return;

            _measurementUnitSystem = normalized;
            PopulateIndentSizeOptions();
            SyncIndentSizeSelectorFromPreference();
        }

        public void ApplySpellCheckPreference(bool enabled)
        {
            _isSpellCheckEnabled = enabled;
            ResetWebSpelling();
            UpdateSpellCheckLanguageChooserText();
        }

        /// <summary>Called by the Settings panel whenever the enabled-language set or custom-word
        /// list changes, so an already-open editor re-scans immediately instead of waiting for the
        /// next keystroke.</summary>
        public void RefreshSpellCheckLanguages()
        {
            if (_isSpellCheckEnabled)
                ScheduleSpellCheck();
            UpdateSpellCheckLanguageChooserText();
        }

        internal static void RefreshOpenSpellCheckEditors()
        {
            foreach (var window in Application.Current.Windows.OfType<Window>().ToArray())
            {
                if (window is NoteEditorWindow editor && !editor._isDisposed) editor.RefreshSpellCheckLanguages();
                else if (window is EditorWorkspaceWindow workspace) workspace.RefreshSpellCheckLanguages();
            }
        }

        /// <summary>Status-bar chip mirroring Word/LibreOffice's bottom-bar language indicator -
        /// shows the single active proofing language using the full "{native name} ({name in the
        /// app's current UI language})" label, and doubles as the entry point for the quick
        /// language-picker menu below.</summary>
        private void UpdateSpellCheckLanguageChooserText()
        {
            if (SpellCheckLanguageChooserText is null)
                return;

            if (!_isSpellCheckEnabled)
            {
                SpellCheckLanguageChooserText.Text = LocalizationService.GetString("SpellCheckLanguageChooserOff");
                return;
            }

            var settings = AppSettingsService.Load();
            SpellCheckLanguageChooserText.Text = !string.IsNullOrEmpty(settings.SpellCheckLanguageKey)
                ? SpellCheckDictionaryService.GetFullLanguageLabel(settings.SpellCheckLanguageKey)
                : LocalizationService.GetString("SpellCheckLanguageChooserNone");
        }

        /// <summary>Quick language picker, like clicking the language indicator in Word/LibreOffice's
        /// status bar - single-select (only one language is ever active at a time, matching that
        /// model rather than checking against several dictionaries at once), and only offers
        /// already-downloaded dictionaries; adding new languages stays in Settings, matching how
        /// Word's own status-bar picker only lists installed proofing languages rather than
        /// duplicating the full language-install flow inline. Also offers a one-click way to turn
        /// spell check off entirely, without a trip to Settings.</summary>
        private void SpellCheckLanguageChooserButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button)
                return;

            var settings = AppSettingsService.Load();
            var activeKey = settings.SpellCheckLanguageKey;

            var downloadedLanguages = SpellCheckDictionaryService.GetSupportedLanguages()
                .Where(language => SpellCheckDictionaryService.IsDictionaryDownloaded(language.Key))
                .ToList();

            var menu = new ContextMenu
            {
                Placement = PlacementMode.Top,
                PlacementTarget = button
            };

            if (downloadedLanguages.Count == 0)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = LocalizationService.GetString("SpellCheckLanguageChooserNoneDownloaded"),
                    IsEnabled = false
                });
            }
            else
            {
                foreach (var language in downloadedLanguages)
                {
                    var item = new MenuItem
                    {
                        Header = SpellCheckDictionaryService.GetFullLanguageLabel(language.Key),
                        IsCheckable = true,
                        IsChecked = string.Equals(language.Key, activeKey, StringComparison.OrdinalIgnoreCase),
                        Tag = language.Key
                    };
                    item.Click += SpellCheckLanguageMenuItem_Click;
                    menu.Items.Add(item);
                }
            }

            menu.Items.Add(new Separator());
            var customWords = new MenuItem { Header = LocalizationService.GetString("SpellCheckCustomDictionary") + "…" };
            customWords.Click += (_, _) => SpellCheckWordsDialog.ManageCustomDictionary(GetDialogOwnerWindow());
            menu.Items.Add(customWords);
            var ignoredWords = new MenuItem
            {
                Header = string.Format(LocalizationService.GetString("SpellCheckManageIgnoredCount"), _sessionIgnoredWords.Count)
            };
            ignoredWords.Click += (_, _) => ManageIgnoredSpellCheckWords();
            menu.Items.Add(ignoredWords);
            menu.Items.Add(new Separator());
            var disableItem = new MenuItem
            {
                Header = LocalizationService.GetString("SpellCheckDisableEntirely"),
                IsEnabled = _isSpellCheckEnabled
            };
            disableItem.Click += DisableSpellCheckMenuItem_Click;
            menu.Items.Add(disableItem);

            button.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private void ManageIgnoredSpellCheckWords()
        {
            var dialog = new SpellCheckWordsDialog(_sessionIgnoredWords, ignored: true) { Owner = GetDialogOwnerWindow() };
            if (dialog.ShowDialog() != true) return;
            _sessionIgnoredWords.Clear(); _sessionIgnoredWords.UnionWith(dialog.Words); ScheduleSpellCheck();
        }

        private void DisableSpellCheckMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var settings = AppSettingsService.Load();
            if (!settings.EnableSpellCheck)
                return;

            settings.EnableSpellCheck = false;
            AppSettingsService.Save(settings);
            BroadcastSpellCheckPreference(false);
        }

        /// <summary>Single-select, like a radio group - picking a language always makes it the sole
        /// active one (matching Word/LibreOffice's one-proofing-language model). Deliberately
        /// ignores the menu item's own checked state after the click (WPF auto-toggles it before
        /// this handler runs) and just always activates the clicked language - there's no
        /// "uncheck to select none" here, since "Disable spell check" already covers that.</summary>
        private void SpellCheckLanguageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string key })
                return;

            var settings = AppSettingsService.Load();
            settings.SpellCheckLanguageKey = key;

            // Picking a language from this chooser is a clear signal the user wants spell check
            // active - mirrors Word, where selecting a proofing language just works rather than
            // silently no-opping because a separate master switch is still off.
            if (!settings.EnableSpellCheck)
                settings.EnableSpellCheck = true;

            AppSettingsService.Save(settings);
            BroadcastSpellCheckPreference(settings.EnableSpellCheck);
        }

        private static void BroadcastSpellCheckPreference(bool enabled)
        {
            foreach (var window in Application.Current.Windows.OfType<Window>())
            {
                switch (window)
                {
                    case NoteEditorWindow editorWindow:
                        editorWindow.ApplySpellCheckPreference(enabled);
                        break;
                    case EditorWorkspaceWindow tabsWindow:
                        tabsWindow.ApplySpellCheckPreference(enabled);
                        break;
                }
            }
        }

        public UIElement? DetachEditorContentForHosting()
        {
            // Peel accidental chrome first, then unwrap FeatureWindowShell so the tabs window
            // (which already has chrome + FeatureWindowShell) does not get a nested caption/frame.
            var content = Services.ShellWindowChrome.DetachContent(this);
            if (content is Controls.FeatureWindowShell shell)
            {
                var body = shell.Body as UIElement;
                shell.Body = null!;
                return body;
            }

            return content;
        }

        /// <param name="disposeAiBackendSynchronously">
        /// Kept for compat with EditorWorkspaceWindow.Closed sweep; previously per-tab
        /// LLamaSharpWorkerAdapter disposal could block ~3s. With app-scoped AiBackendHost
        /// the backend is singleton and app-lifetime only (App.OnExit calls Shutdown), so
        /// per-tab close no longer tears it down - parameter is now ignored.
        /// </param>
        public void DisposeHostedEditor(bool disposeAiBackendSynchronously = false)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _webOutputCancellation?.Cancel();
            _recoverySnapshot?.Dispose();
            _recoverySnapshot = null;
            Animations.MotionPolicy.Changed -= OnWebMotionChanged;
            if (_webEditor is not null) WebEditorSpare.ReleaseParking(_webEditor);
            _webEditor?.Dispose();

            // No per-tab backend teardown: AiBackendHost.Shared is singleton, disposed only on App.OnExit.
            _ = disposeAiBackendSynchronously;

            StopAutoSaveTimer();
            _findHighlightDebounceTimer?.Stop();
            Loaded -= NoteEditorWindow_Loaded;
            RootGrid.Loaded -= NoteEditorWindow_Loaded;
            RootGrid.PreviewKeyDown -= RootGrid_PreviewKeyDown;
            FontButton.ToolTipOpening -= FontButton_ToolTipOpening;
            DataContextChanged -= NoteEditorWindow_DataContextChanged;
            AttachEditorSettingsSource(null);
            _flashcardConversionCancellationSource?.Cancel();
            _flashcardConversionCancellationSource?.Dispose();
            _flashcardConversionCancellationSource = null;
            _mindMapConversionCancellationSource?.Cancel();
            _mindMapConversionCancellationSource?.Dispose();
            _mindMapConversionCancellationSource = null;
            _testConversionCancellationSource?.Cancel();
            _testConversionCancellationSource?.Dispose();
            _testConversionCancellationSource = null;
            ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
            AiGenerationStateChanged -= NoteEditorWindow_AiGenerationStateChanged;
            AiFeatureGate.Changed -= NoteEditorWindow_AiFeatureGateChanged;
        }

        private Window GetDialogOwnerWindow()
        {
            return _workspaceOwner ?? Window.GetWindow(RootGrid) ?? Application.Current.MainWindow ?? this;
        }

        private void NoteEditorWindow_Closing(object sender, CancelEventArgs e)
        {
            if (WindowContentEnterHelper.ShouldBypassCloseHandling(this)) return;
            if (!_allowCloseWithoutPrompt && !ConfirmCloseIfNeeded())
            {
                e.Cancel = true;
                return;
            }

            _allowCloseWithoutPrompt = true;
            if (!_windowMotionRegistered || UiMotion.IsMotionDisabled) PerformEditorCloseCleanup();
        }

        private void PerformEditorCloseCleanup() => DisposeHostedEditor();

        public bool ConfirmCloseIfNeeded()
        {
            var snapshotReady = FlushWebEditor();
            if (snapshotReady && !HasUnsavedChanges())
                return true;
            if (!snapshotReady) ReportWorkspaceSaveFailure();

            var documentTitle = ResolveEditorTitleForPrompt();
            var result = ModernDialog.Show(
                GetDialogOwnerWindow(),
                LocalizationService.GetString("UnsavedChanges"),
                string.Format(LocalizationService.GetString("UnsavedChangesConfirmationFormat"), documentTitle),
                ModernDialogTone.Warning,
                LocalizationService.GetString("LeaveWithoutSaving"),
                LocalizationService.GetString("Cancel"),
                LocalizationService.GetString("SaveAndExit"),
                primaryStyle: ModernDialogButtonStyle.Danger,
                secondaryStyle: ModernDialogButtonStyle.Primary);

            switch (result)
            {
                case ModernDialogResult.Primary:
                    return true;
                case ModernDialogResult.Secondary:
                    _allowCloseWithoutPrompt = true;
                    var saved = SaveCurrentDocument();
                    if (!saved)
                        _allowCloseWithoutPrompt = false;
                    return saved;
                default:
                    return false;
            }
        }

        private string ResolveEditorTitleForPrompt()
        {
            var title = TitleTextBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(title))
                return title;

            title = _currentDocument?.Title?.Trim() ?? string.Empty;
            return string.IsNullOrWhiteSpace(title)
                ? LocalizationService.GetString("NewNoteTitle")
                : title;
        }

        private void IgnoreMisspelledWordForSession(string word)
        {
            _sessionIgnoredWords.Add(word);
            ScheduleSpellCheck();
        }

        private void AddWordToCustomDictionary(string word)
        {
            var settings = AppSettingsService.Load();
            settings.SpellCheckCustomWords ??= new List<string>();
            if (!settings.SpellCheckCustomWords.Contains(word, StringComparer.OrdinalIgnoreCase))
            {
                settings.SpellCheckCustomWords.Add(word);
                AppSettingsService.Save(settings);
            }

            RefreshOpenSpellCheckEditors();
        }

        private void EditorField_TextChanged(object sender, TextChangedEventArgs e)
        {
            // A late photo-load settle must not acknowledge title/tag edits made after load.
            UpdateEditedIndicator();
        }

        private void UpdateOnlineSearchAvailability()
        {
            // Online search was removed from note-editor chrome (v2).
        }

        private void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_findBarOpen)
                CloseFindBar();
            else
                OpenFindBar(focusReplace: false);
        }

        private void OpenFindBar(bool focusReplace)
        {
            var wasOpen = _findBarOpen;
            if (!wasOpen)
            {
                FindMatchCaseToggle.IsChecked = _lastFindMatchCase;
                FindWholeWordToggle.IsChecked = _lastFindWholeWord;
                FindWrapAroundToggle.IsChecked = _lastFindWrapAround;
                FindReplacementBox.Text = _lastReplacementText ?? string.Empty;
                FindQueryBox.Text = ResolveInitialFindText() ?? string.Empty;
                SetFindReplaceRowVisible(focusReplace);
            }
            else if (focusReplace)
            {
                SetFindReplaceRowVisible(true);
            }

            _findBarOpen = true;
            FindReplaceBar.Visibility = Visibility.Visible;
            UpdateFindBarButtons();
            UpdateEditorToolButtonStates();
            RefreshFindHighlights();
            AnimateCollapsingRow(FindReplaceRow, FindReplaceBar, expand: true);

            if (focusReplace)
            {
                FindReplacementBox.SelectAll();
                FindReplacementBox.Focus();
            }
            else
            {
                FindQueryBox.SelectAll();
                FindQueryBox.Focus();
            }
        }

        private void CloseFindBar()
        {
            if (!_findBarOpen && FindReplaceBar.Visibility != Visibility.Visible)
                return;

            RememberFindState();
            _findBarOpen = false;
            _findHighlightDebounceTimer?.Stop();
            UpdateEditorToolButtonStates();
            ClearFindHighlights();
            FindStatusText.Text = LocalizationService.GetString("FindReplaceEnterSearch");
            AnimateCollapsingRow(
                FindReplaceRow,
                FindReplaceBar,
                expand: false,
                onCollapsed: () =>
                {
                    if (!_findBarOpen)
                        FindReplaceBar.Visibility = Visibility.Collapsed;
                });
            _webEditor?.Focus();
        }

        private void SetFindReplaceRowVisible(bool visible)
        {
            FindReplaceToggle.IsChecked = visible;
            FindReplaceReplaceRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AnimateCollapsingRow(RowDefinition row, FrameworkElement content, bool expand,
            Action? onCollapsed = null, Action? onExpanded = null)
            => UiMotion.AnimateLayoutReveal(content, expand,
                () => { if (expand) onExpanded?.Invoke(); else onCollapsed?.Invoke(); }, row: row);

        private void RememberFindState()
        {
            _lastSearchQuery = FindQueryBox.Text;
            _lastReplacementText = FindReplacementBox.Text;
            _lastFindMatchCase = FindMatchCaseToggle.IsChecked == true;
            _lastFindWholeWord = FindWholeWordToggle.IsChecked == true;
            _lastFindWrapAround = FindWrapAroundToggle.IsChecked == true;
        }

        private void UpdateFindBarButtons()
        {
            var hasSearch = !string.IsNullOrEmpty(FindQueryBox.Text);
            FindPreviousButton.IsEnabled = hasSearch;
            FindNextButton.IsEnabled = hasSearch;
            ReplaceButton.IsEnabled = hasSearch;
            ReplaceAllButton.IsEnabled = hasSearch;
        }

        private void ScheduleFindHighlights()
        {
            _findHighlightDebounceTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _findHighlightDebounceTimer.Stop();
            _findHighlightDebounceTimer.Tick -= FindHighlightDebounceTimer_Tick;
            _findHighlightDebounceTimer.Tick += FindHighlightDebounceTimer_Tick;
            _findHighlightDebounceTimer.Start();
        }

        private void FindHighlightDebounceTimer_Tick(object? sender, EventArgs e)
        {
            _findHighlightDebounceTimer?.Stop();
            if (_findBarOpen)
                RefreshFindHighlights();
        }

        private void RefreshFindHighlights()
        {
            _findHighlightDebounceTimer?.Stop();
            _ = RefreshWebFindAsync();
        }

        private void ApplyFindStatus(FindReplaceResult result)
        {
            if (result.ReplacedCount > 0 && result.MatchCount == 0)
            {
                FindStatusText.Text = string.Format(
                    LocalizationService.GetString("FindReplaceReplacedCountFormat"),
                    result.ReplacedCount);
                return;
            }

            var prefix = result.ReplacedCount > 0
                ? string.Format(LocalizationService.GetString("FindReplaceReplacedCountFormat"), result.ReplacedCount) + " - "
                : string.Empty;

            if (string.IsNullOrEmpty(FindQueryBox.Text))
            {
                FindStatusText.Text = LocalizationService.GetString("FindReplaceEnterSearch");
                return;
            }

            if (result.MatchCount == 0)
            {
                FindStatusText.Text = prefix + LocalizationService.GetString("FindReplaceNoMatches");
                return;
            }

            if (!result.Found)
            {
                FindStatusText.Text = prefix + string.Format(
                    LocalizationService.GetString("FindReplaceMatchesFormat"),
                    result.MatchCount);
                return;
            }

            var key = result.Wrapped
                ? "FindReplaceWrappedResultFormat"
                : "FindReplaceResultFormat";
            FindStatusText.Text = prefix + string.Format(
                LocalizationService.GetString(key),
                result.ActiveIndex + 1,
                result.MatchCount);
        }

        private void FindQueryBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_findBarOpen)
                return;

            _webFindReplaced = 0;
            RememberFindState();
            UpdateFindBarButtons();
            ClearFindHighlights();
            if (string.IsNullOrEmpty(FindQueryBox.Text))
                RefreshFindHighlights();
            else
                ScheduleFindHighlights();
        }

        private void FindReplacementBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_findBarOpen)
                RememberFindState();
        }

        private void FindOptions_Changed(object sender, RoutedEventArgs e)
        {
            if (!_findBarOpen || FindQueryBox == null)
                return;

            _webFindReplaced = 0;
            RememberFindState();
            RefreshFindHighlights();
        }

        private void FindReplaceToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_findBarOpen || FindReplaceReplaceRow == null)
                return;

            FindReplaceReplaceRow.Visibility = FindReplaceToggle.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
            AnimateCollapsingRow(FindReplaceRow, FindReplaceBar, expand: true);
        }

        private void FindQueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                FindPreviousButton_Click(sender, e);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                FindNextButton_Click(sender, e);
                e.Handled = true;
            }
        }

        private void FindReplacementBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                ReplaceButton_Click(sender, e);
                e.Handled = true;
            }
        }

        private void FindPreviousButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(FindQueryBox.Text)) return;
            RememberFindState();
            _ = WebFindStepAsync(FindQueryBox.Text, FindMatchCaseToggle.IsChecked == true, FindWholeWordToggle.IsChecked == true, FindWrapAroundToggle.IsChecked == true, -1);
        }

        private void FindNextButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(FindQueryBox.Text)) return;
            RememberFindState();
            _ = WebFindStepAsync(FindQueryBox.Text, FindMatchCaseToggle.IsChecked == true, FindWholeWordToggle.IsChecked == true, FindWrapAroundToggle.IsChecked == true, 1);
        }

        private void ReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(FindQueryBox.Text)) return;
            RememberFindState();
            _ = WebReplaceAsync(all: false);
        }

        private void ReplaceAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(FindQueryBox.Text)) return;
            RememberFindState();
            _ = WebReplaceAsync(all: true);
        }

        private void CloseFindBarButton_Click(object sender, RoutedEventArgs e)
            => CloseFindBar();

        private bool TryHandleFindReplaceKey(KeyEventArgs e)
        {
            if (e.Handled) return false;
            if (_findBarOpen && e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) CloseFindBar();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.F or Key.H) OpenFindBar(focusReplace: e.Key == Key.H);
            else if (e.Key == Key.F3 && !string.IsNullOrWhiteSpace(_lastSearchQuery))
                _ = WebFindStepAsync(_lastSearchQuery, _lastFindMatchCase, _lastFindWholeWord, _lastFindWrapAround, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            else return false;
            e.Handled = true;
            return true;
        }

        private string? ResolveInitialFindText()
        {
            return ScribDoc.Text(_webToolbarState?["selectionText"]) ?? _lastSearchQuery;
        }

        private void RootGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            TryHandleFindReplaceKey(e);
        }

        private bool IsAnyAiConversionInProgress()
        {
            return _isConvertingToFlashcards || _isConvertingToMindMap || _isConvertingToTest;
        }

        private CancellationTokenSource? GetActiveCancellationSource()
        {
            if (_isConvertingToFlashcards) return _flashcardConversionCancellationSource;
            if (_isConvertingToMindMap) return _mindMapConversionCancellationSource;
            if (_isConvertingToTest) return _testConversionCancellationSource;
            return null;
        }

        private void AiCancelButton_Click(object sender, RoutedEventArgs e)
        {
            var cts = GetActiveCancellationSource();
            if (cts is null)
                return;

            cts.Cancel();

            // Cancelling doesn't stop the worker mid-generation (it just discards the eventual
            // response - see LLamaSharpWorkerAdapter's RequestId filtering), so there can be a
            // real gap between this click and the status indicator actually clearing. Disable
            // (the style dims disabled buttons, see EditorDangerToolButtonStyle's IsEnabled
            // trigger) and swap the tooltip immediately so the click visibly registered instead
            // of looking inert or inviting a repeat click. The button is icon-only, so feedback
            // goes through ToolTip/opacity rather than resizing button text to fit new content.
            AiCancelButton.IsEnabled = false;
            AiCancelButton.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("[AiCancelling]") { Source = LocalizationProvider.Instance });
        }

        /// Shown at the start of a conversion, hidden unconditionally in that conversion's
        /// `finally` block - deliberately not tied to the generic status-indicator show/hide
        /// helpers below, since those are also used for non-cancelable messages (e.g. "Version
        /// restored") that have no business offering a Cancel button.
        private void ShowAiCancelButton()
        {
            AiCancelButton.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("[Cancel]") { Source = LocalizationProvider.Instance });
            AiCancelButton.IsEnabled = true;
            AiCancelButton.Visibility = Visibility.Visible;
            AnimateStatusIndicatorRow(expand: true);
        }

        private void HideAiCancelButton()
        {
            AiCancelButton.Visibility = Visibility.Collapsed;
            if (StatusIndicatorText.Visibility != Visibility.Visible) AnimateStatusIndicatorRow(expand: false);
        }

        private void SetAiConversionButtonsEnabled(bool isEnabled)
        {
            if (!AiFeatureGate.IsEnabled)
            {
                ConvertMenuButton.IsEnabled = false;
                return;
            }

            ConvertMenuButton.IsEnabled = isEnabled;
        }

        private void ApplyAiConvertVisibility()
        {
            if (ConvertMenuButton is null)
                return;

            var enabled = AiFeatureGate.IsEnabled;
            ConvertMenuButton.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled)
            {
                ConvertMenuButton.IsEnabled = false;
                CancelInFlightAiConversion();
                return;
            }

            if (!IsAnyAiConversionInProgress())
                ConvertMenuButton.IsEnabled = !IsAiGenerationInProgress;
        }

        private void CancelInFlightAiConversion()
        {
            if (!IsAnyAiConversionInProgress())
                return;

            GetActiveCancellationSource()?.Cancel();
        }

        private void NoteEditorWindow_AiFeatureGateChanged(object? sender, EventArgs e)
        {
            if (_isDisposed)
                return;

            Dispatcher.Invoke(ApplyAiConvertVisibility);
        }

        /// With app-scoped AiBackendHost, only one worker process exists and its SemaphoreSlim
        /// serializes generations; this still mirrors the global IsAiGenerationInProgress flag
        /// onto every OTHER tab's Convert button so a second generation can't be queued while
        /// one is running. The actively-converting tab manages its own button directly in its
        /// click handler/finally block, so it's skipped here to avoid fighting that.
        private void NoteEditorWindow_AiGenerationStateChanged(object? sender, EventArgs e)
        {
            if (_isDisposed || IsAnyAiConversionInProgress())
                return;

            SetAiConversionButtonsEnabled(!IsAiGenerationInProgress);
        }

        private void ConvertMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (!AiFeatureGate.IsEnabled)
                return;

            UpdateStudyCoverageMenuChecks();
            if (sender is Button { ContextMenu: { } menu } button)
                UiMotion.OpenContextMenu(menu, button);
        }

        private void StudyCoverageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string tag }
                || !Enum.TryParse<StudyCoverageMode>(tag, ignoreCase: true, out var coverage))
                return;

            var settings = AppSettingsService.Load();
            settings.StudyCoverage = StudyPlanCoordinator.NormalizeCoverage(coverage);
            AppSettingsService.Save(settings);
            UpdateStudyCoverageMenuChecks();
        }

        private void UpdateStudyCoverageMenuChecks()
        {
            var coverage = StudyPlanCoordinator.NormalizeCoverage(AppSettingsService.Load().StudyCoverage);
            StudyCoverageAutoMenuItem.IsChecked = coverage == StudyCoverageMode.Auto;
            StudyCoverageBalancedMenuItem.IsChecked = coverage == StudyCoverageMode.Balanced;
            StudyCoverageThoroughMenuItem.IsChecked = coverage == StudyCoverageMode.Thorough;
        }

        private void FileMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { ContextMenu: { } menu } button)
                UiMotion.OpenContextMenu(menu, button);
        }

        private void ZoomMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { ContextMenu: { } menu } button)
                UiMotion.OpenContextMenu(menu, button);
        }

        private async void ConvertToFlashcardsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!AiFeatureGate.IsEnabled)
                return;

            if (IsAnyAiConversionInProgress() || IsAiGenerationInProgress)
                return;

            var plainText = GetEditorAiText();
            if (string.IsNullOrWhiteSpace(plainText))
            {
                ModernMessageBox.Show(
                    LocalizationService.GetString("ConvertToFlashcardsEmpty"),
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (!TryConfirmSelectedAiModelDownload(out var selectedModel))
                return;

            _isConvertingToFlashcards = true;
            BeginAiGeneration();
            SetAiConversionButtonsEnabled(false);
            ShowAiCancelButton();
            ShowPersistentStatusIndicator(LocalizationService.GetString("ConvertToFlashcardsInProgress"));

            var cts = new CancellationTokenSource();
            _flashcardConversionCancellationSource = cts;

            int? flashcardsSuccessfulPacketCount = null;
            int? flashcardsTotalPacketCount = null;
            var acceptProgress = true;
            var progress = new Progress<AiGenerationProgress>(status =>
            {
                if (_isDisposed || !acceptProgress) return;
                if (status.SuccessfulPacketCount.HasValue)
                {
                    flashcardsSuccessfulPacketCount = status.SuccessfulPacketCount;
                    flashcardsTotalPacketCount = status.TotalPacketCount;
                }

                var text = BuildAiProgressText(status, null, null, out var useAnimation);

                if (useAnimation)
                    ShowPersistentStatusIndicator(text, pulse: true);
                else
                    ShowPersistentStatusIndicatorWithoutAnimation(text);
            });

            void CloseAiStatus()
            {
                acceptProgress = false;
                DismissStatusIndicator();
            }

            var restoreAutoSave = false;
            try
            {
                restoreAutoSave = TemporarilyDisableAutoSaveForAi();
                await EnsureAiModelAvailableAsync(selectedModel, progress, cts.Token);
                var documentTitle = ResolveEditorTitleForPrompt();
                var studyContext = await _studyPlanCoordinator.GetOrCreateAsync(
                    plainText,
                    selectedModel.Key,
                    AppSettingsService.Load().StudyCoverage,
                    progress,
                    cts.Token);
                var flashcards = await _flashcardConversionService.ConvertToFlashcardsAsync(
                    studyContext,
                    progress,
                    cts.Token);
                RestoreAutoSaveAfterAi(ref restoreAutoSave);

                if (_isDisposed) return;

                if (flashcards.Count == 0)
                {
                    CloseAiStatus();
                    ModernMessageBox.Show(
                        LocalizationService.GetString("ConvertToFlashcardsParseFailed"),
                        LocalizationService.GetString("Error"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var modelDisplayName = BundledModelHostService.Instance.GetSelectedModelDisplayName();
                var flashcardsMainWindow = Application.Current.MainWindow as MainWindow;

                flashcardsMainWindow?.EditorWorkspace.OpenFlashcards(new FlashcardSetDocument
                {
                    Cards = flashcards.ToList(), Title = documentTitle, Tags = ParseTags(TagsTextBox.Text).ToList(),
                    AiModelDisplayName = modelDisplayName, SourceNoteId = _currentDocument?.Id
                }, draft: true);

                ShowStatusIndicator(BuildAiSuccessText(
                    "ConvertToFlashcardsSuccess",
                    "ConvertToFlashcardsSuccessPartialFormat",
                    flashcardsSuccessfulPacketCount,
                    flashcardsTotalPacketCount,
                    flashcards.Count,
                    studyContext.TargetCount));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                CloseAiStatus();
            }
            catch (OperationCanceledException ex) when (!_isDisposed)
            {
                CloseAiStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("ConvertToFlashcardsFailed")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (AiInputRejectedException ex) when (!_isDisposed)
            {
                CloseAiStatus();
                ModernMessageBox.Show(
                    ex.Message,
                    LocalizationService.GetString("AiInputRejectedTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (TimeoutException ex) when (!_isDisposed)
            {
                CloseAiStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("AiGenerationTimedOut")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (AiModelDownloadException ex) when (!_isDisposed)
            {
                CloseAiStatus();
                ModernDialog.ShowError(GetDialogOwnerWindow(), LocalizationService.GetString("Error"), ex.Message);
            }
            catch (Exception ex) when (!_isDisposed)
            {
                CloseAiStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("ConvertToFlashcardsFailed")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                RestoreAutoSaveAfterAi(ref restoreAutoSave);
                _isConvertingToFlashcards = false;
                EndAiGeneration();
                SetAiConversionButtonsEnabled(true);
                HideAiCancelButton();
                cts.Dispose();
                if (_flashcardConversionCancellationSource == cts)
                    _flashcardConversionCancellationSource = null;
            }
        }

        private async void ConvertToMindMapButton_Click(object sender, RoutedEventArgs e)
        {
            if (!AiFeatureGate.IsEnabled)
                return;

            if (IsAnyAiConversionInProgress() || IsAiGenerationInProgress)
                return;

            var plainText = GetEditorAiText();
            if (string.IsNullOrWhiteSpace(plainText))
            {
                ModernMessageBox.Show(
                    LocalizationService.GetString("ConvertToMindMapEmpty"),
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (!TryConfirmSelectedAiModelDownload(out var selectedModel))
                return;

            _isConvertingToMindMap = true;
            BeginAiGeneration();
            SetAiConversionButtonsEnabled(false);
            ShowAiCancelButton();
            ShowPersistentStatusIndicator(LocalizationService.GetString("ConvertToMindMapInProgress"));

            var cts = new CancellationTokenSource();
            _mindMapConversionCancellationSource = cts;

            int? mindMapSuccessfulPacketCount = null;
            int? mindMapTotalPacketCount = null;
            var acceptMindMapProgress = true;
            var progress = new Progress<AiGenerationProgress>(status =>
            {
                if (_isDisposed || !acceptMindMapProgress) return;
                if (status.SuccessfulPacketCount.HasValue)
                {
                    mindMapSuccessfulPacketCount = status.SuccessfulPacketCount;
                    mindMapTotalPacketCount = status.TotalPacketCount;
                }

                var text = BuildAiProgressText(
                    status,
                    processingStatusKey: "ConvertToMindMapStatusProcessing",
                    finalizingStatusKey: "ConvertToMindMapStatusFinalizing",
                    out var useAnimation);

                if (useAnimation)
                    ShowPersistentStatusIndicator(text, pulse: true);
                else
                    ShowPersistentStatusIndicatorWithoutAnimation(text);
            });

            void CloseMindMapStatus()
            {
                acceptMindMapProgress = false;
                DismissStatusIndicator();
            }

            var restoreAutoSave = false;
            try
            {
                restoreAutoSave = TemporarilyDisableAutoSaveForAi();
                await EnsureAiModelAvailableAsync(selectedModel, progress, cts.Token);
                var documentTitle = ResolveEditorTitleForPrompt();
                var studyContext = await _studyPlanCoordinator.GetOrCreateAsync(
                    plainText,
                    selectedModel.Key,
                    AppSettingsService.Load().StudyCoverage,
                    progress,
                    cts.Token);
                var mindMap = await _mindMapConversionService.ConvertToMindMapAsync(
                    documentTitle,
                    studyContext,
                    progress,
                    cts.Token);
                RestoreAutoSaveAfterAi(ref restoreAutoSave);

                if (_isDisposed) return;

                if (mindMap is null || mindMap.Children.Count == 0)
                {
                    CloseMindMapStatus();
                    ModernMessageBox.Show(
                        LocalizationService.GetString("ConvertToMindMapParseFailed"),
                        LocalizationService.GetString("Error"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var modelDisplayName = BundledModelHostService.Instance.GetSelectedModelDisplayName();

                // The workspace supplies the shared note-link options and opens the result as a draft.
                var mainWindow = Application.Current.MainWindow as MainWindow;

                mainWindow?.EditorWorkspace.OpenMindMap(new MindMapDocument
                {
                    Root = mindMap, Title = documentTitle, Tags = ParseTags(TagsTextBox.Text).ToList(),
                    AiModelDisplayName = modelDisplayName, SourceNoteId = _currentDocument?.Id
                }, draft: true);

                ShowStatusIndicator(BuildAiSuccessText(
                    "ConvertToMindMapSuccess",
                    "ConvertToMindMapSuccessPartialFormat",
                    mindMapSuccessfulPacketCount,
                    mindMapTotalPacketCount,
                    studyContext.TargetCount,
                    studyContext.TargetCount));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                CloseMindMapStatus();
            }
            catch (OperationCanceledException ex) when (!_isDisposed)
            {
                CloseMindMapStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("ConvertToMindMapFailed")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (AiInputRejectedException ex) when (!_isDisposed)
            {
                CloseMindMapStatus();
                ModernMessageBox.Show(
                    ex.Message,
                    LocalizationService.GetString("AiInputRejectedTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (TimeoutException ex) when (!_isDisposed)
            {
                CloseMindMapStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("AiGenerationTimedOut")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (AiModelDownloadException ex) when (!_isDisposed)
            {
                CloseMindMapStatus();
                ModernDialog.ShowError(GetDialogOwnerWindow(), LocalizationService.GetString("Error"), ex.Message);
            }
            catch (Exception ex) when (!_isDisposed)
            {
                CloseMindMapStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("ConvertToMindMapFailed")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                RestoreAutoSaveAfterAi(ref restoreAutoSave);
                _isConvertingToMindMap = false;
                EndAiGeneration();
                SetAiConversionButtonsEnabled(true);
                HideAiCancelButton();
                cts.Dispose();
                if (_mindMapConversionCancellationSource == cts)
                    _mindMapConversionCancellationSource = null;
            }
        }

        private async void ConvertToTestButton_Click(object sender, RoutedEventArgs e)
        {
            if (!AiFeatureGate.IsEnabled)
                return;

            if (IsAnyAiConversionInProgress() || IsAiGenerationInProgress)
                return;

            var plainText = GetEditorAiText();
            if (string.IsNullOrWhiteSpace(plainText))
            {
                ModernMessageBox.Show(
                    LocalizationService.GetString("ConvertToTestEmpty"),
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (!TryConfirmSelectedAiModelDownload(out var selectedModel))
                return;

            _isConvertingToTest = true;
            BeginAiGeneration();
            SetAiConversionButtonsEnabled(false);
            ShowAiCancelButton();
            ShowPersistentStatusIndicator(LocalizationService.GetString("ConvertToTestInProgress"));

            var cts = new CancellationTokenSource();
            _testConversionCancellationSource = cts;

            int? quizSuccessfulPacketCount = null;
            int? quizTotalPacketCount = null;
            var acceptQuizProgress = true;
            var progress = new Progress<AiGenerationProgress>(status =>
            {
                if (_isDisposed || !acceptQuizProgress) return;
                if (status.SuccessfulPacketCount.HasValue)
                {
                    quizSuccessfulPacketCount = status.SuccessfulPacketCount;
                    quizTotalPacketCount = status.TotalPacketCount;
                }

                var text = BuildAiProgressText(
                    status,
                    processingStatusKey: "ConvertToTestStatusProcessing",
                    finalizingStatusKey: "ConvertToTestStatusFinalizing",
                    out var useAnimation);

                if (useAnimation)
                    ShowPersistentStatusIndicator(text, pulse: true);
                else
                    ShowPersistentStatusIndicatorWithoutAnimation(text);
            });

            void CloseQuizStatus()
            {
                acceptQuizProgress = false;
                DismissStatusIndicator();
            }

            var restoreAutoSave = false;
            try
            {
                restoreAutoSave = TemporarilyDisableAutoSaveForAi();
                await EnsureAiModelAvailableAsync(selectedModel, progress, cts.Token);
                var documentTitle = ResolveEditorTitleForPrompt();
                var studyContext = await _studyPlanCoordinator.GetOrCreateAsync(
                    plainText,
                    selectedModel.Key,
                    AppSettingsService.Load().StudyCoverage,
                    progress,
                    cts.Token);
                var quiz = await _quizConversionService.ConvertToQuizAsync(
                    documentTitle,
                    studyContext,
                    _currentDocument?.Id,
                    progress,
                    cts.Token);
                RestoreAutoSaveAfterAi(ref restoreAutoSave);

                if (_isDisposed) return;

                if (quiz is null || quiz.Questions.Count == 0)
                {
                    CloseQuizStatus();
                    ModernMessageBox.Show(
                        LocalizationService.GetString("ConvertToTestParseFailed"),
                        LocalizationService.GetString("Error"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var modelDisplayName = BundledModelHostService.Instance.GetSelectedModelDisplayName();
                quiz.AiModelDisplayName = modelDisplayName;
                quiz.SourceNoteId = _currentDocument?.Id;
                quiz.Tags = ParseTags(TagsTextBox.Text).ToList();

                var quizMainWindow = Application.Current.MainWindow as MainWindow;

                quiz.Title = documentTitle;
                quizMainWindow?.EditorWorkspace.OpenQuiz(quiz, draft: true);

                ShowStatusIndicator(BuildAiSuccessText(
                    "ConvertToTestSuccess",
                    "ConvertToTestSuccessPartialFormat",
                    quizSuccessfulPacketCount,
                    quizTotalPacketCount,
                    quiz.Questions.Count,
                    studyContext.TargetCount));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                CloseQuizStatus();
            }
            catch (OperationCanceledException ex) when (!_isDisposed)
            {
                CloseQuizStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("ConvertToTestFailed")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (AiInputRejectedException ex) when (!_isDisposed)
            {
                CloseQuizStatus();
                ModernMessageBox.Show(
                    ex.Message,
                    LocalizationService.GetString("AiInputRejectedTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (TimeoutException ex) when (!_isDisposed)
            {
                CloseQuizStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("AiGenerationTimedOut")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (AiModelDownloadException ex) when (!_isDisposed)
            {
                CloseQuizStatus();
                ModernDialog.ShowError(GetDialogOwnerWindow(), LocalizationService.GetString("Error"), ex.Message);
            }
            catch (Exception ex) when (!_isDisposed)
            {
                CloseQuizStatus();
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("ConvertToTestFailed")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                RestoreAutoSaveAfterAi(ref restoreAutoSave);
                _isConvertingToTest = false;
                EndAiGeneration();
                SetAiConversionButtonsEnabled(true);
                HideAiCancelButton();
                cts.Dispose();
                if (_testConversionCancellationSource == cts)
                    _testConversionCancellationSource = null;
            }
        }

        private static string BuildAiProgressText(
            AiGenerationProgress status,
            string? processingStatusKey,
            string? finalizingStatusKey,
            out bool useAnimation)
        {
            var baseText = status.Status switch
            {
                AiGenerationStatus.Processing => LocalizationService.GetString(
                    processingStatusKey ?? "ConvertToFlashcardsStatusProcessing"),
                AiGenerationStatus.Finalizing => LocalizationService.GetString(
                    finalizingStatusKey ?? "ConvertToFlashcardsStatusFinalizing"),
                AiGenerationStatus.PreparingAssets => LocalizationService.GetString("ConvertToFlashcardsStatusPreparingAssets"),
                AiGenerationStatus.VerifyingModel => LocalizationService.GetString(BundledModelHostService.ModelVerificationStatusKey),
                AiGenerationStatus.DownloadingModel => LocalizationService.GetString("ConvertToFlashcardsStatusDownloadingModel"),
                AiGenerationStatus.AssetsReady => LocalizationService.GetString("ConvertToFlashcardsStatusAssetsReady"),
                AiGenerationStatus.AnalyzingSource => LocalizationService.GetString("AiStatusAnalyzingStudyFacts"),
                AiGenerationStatus.ValidatingQuestionAnswer => LocalizationService.GetString("AiStatusCheckingQuestionAnswer"),
                AiGenerationStatus.SelectingStudyPoints => LocalizationService.GetString("AiStatusSelectingStudyPoints"),
                AiGenerationStatus.WritingQuestions => LocalizationService.GetString("AiStatusWritingQuestions"),
                AiGenerationStatus.GroundingAnswers => LocalizationService.GetString("AiStatusGroundingAnswers"),
                AiGenerationStatus.FallingBackToCpu => LocalizationService.GetString("AiStatusFallingBackToCpu"),
                _ => ""
            };
            useAnimation = true;

            if (status.PacketIndex.HasValue
                && status.PacketCount.HasValue
                && status.PacketCount.Value > 0)
            {
                var packetCount = Math.Max(1, status.PacketCount.Value);
                var packetIndex = Math.Clamp(status.PacketIndex.Value, 1, packetCount);
                baseText = $"({packetIndex}/{packetCount}) {baseText}";
            }

            if (status.GeneratedChars.HasValue
                && status.Status is AiGenerationStatus.Processing
                    or AiGenerationStatus.ValidatingQuestionAnswer
                    or AiGenerationStatus.SelectingStudyPoints
                    or AiGenerationStatus.WritingQuestions
                    or AiGenerationStatus.GroundingAnswers)
            {
                return string.Format(
                    LocalizationService.GetString("ConvertToFlashcardsStatusGeneratedCharsFormat"),
                    baseText,
                    status.GeneratedChars.Value);
            }

            if (status.Percent.HasValue)
            {
                useAnimation = false;
                return string.Format(LocalizationService.GetString("ConvertToFlashcardsStatusPercentFormat"), baseText, status.Percent.Value);
            }

            return baseText;
        }

        private bool TryConfirmSelectedAiModelDownload(out AiModelInfo selectedModel)
        {
            selectedModel = AiModelManifest.Instance.GetSelectedModel(AppSettingsService.Load());
            if (BundledModelHostService.IsModelDownloaded(selectedModel.Key))
                return true;

            var minimumSizeMb = Math.Max(1, (selectedModel.MinimumBytes + (1024L * 1024L) - 1) / (1024L * 1024L));
            var message = string.Format(
                LocalizationService.GetString("AiModelDownloadRequiredMessageFormat"),
                selectedModel.DisplayName,
                minimumSizeMb);

            return ModernDialog.Show(
                GetDialogOwnerWindow(),
                LocalizationService.GetString("AiModelDownloadRequiredTitle"),
                message,
                ModernDialogTone.Question,
                LocalizationService.GetString("AiModelDownloadAndContinue"),
                LocalizationService.GetString("Cancel"),
                defaultChoice: ModernDialogResult.Cancel) == ModernDialogResult.Primary;
        }

        private static async Task EnsureAiModelAvailableAsync(
            AiModelInfo selectedModel,
            IProgress<AiGenerationProgress> progress,
            CancellationToken cancellationToken)
        {
            progress.Report(new AiGenerationProgress(AiGenerationStatus.PreparingAssets));
            var downloadProgress = new Progress<BundledModelHostService.FlashcardProgress>(status =>
                progress.Report(new AiGenerationProgress(
                    status.StatusKey == BundledModelHostService.ModelVerificationStatusKey
                        ? AiGenerationStatus.VerifyingModel
                        : AiGenerationStatus.DownloadingModel,
                    status.Percent)));

            try
            {
                await BundledModelHostService.Instance.EnsureModelAvailableAsync(
                    selectedModel.Key,
                    downloadProgress,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AiModelDownloadException(
                    string.Format(
                        LocalizationService.GetString("AiModelDownloadFailedForTaskFormat"),
                        selectedModel.DisplayName,
                        ex.Message),
                    ex);
            }

            progress.Report(new AiGenerationProgress(AiGenerationStatus.AssetsReady));
        }

        /// Plain success text unless the planner covered only some contextual packets; then use
        /// the localized partial-coverage variant so the result is not presented as complete.
        private static string BuildAiSuccessText(
            string successKey,
            string partialFormatKey,
            int? successfulPacketCount,
            int? totalPacketCount,
            int? generatedItemCount = null,
            int? targetItemCount = null)
        {
            string message;
            if (successfulPacketCount.HasValue
                && totalPacketCount.HasValue
                && successfulPacketCount.Value < totalPacketCount.Value)
            {
                message = string.Format(
                    LocalizationService.GetString(partialFormatKey),
                    successfulPacketCount.Value,
                    totalPacketCount.Value);
            }
            else
            {
                message = LocalizationService.GetString(successKey);
            }

            return generatedItemCount.HasValue && targetItemCount.HasValue && targetItemCount.Value > 0
                ? string.Format(
                    LocalizationService.GetString("AiGenerationItemCoverageFormat"),
                    message,
                    generatedItemCount.Value,
                    targetItemCount.Value)
                : message;
        }

        private void ShowPersistentStatusIndicator(string message, bool pulse = false)
        {
            AnimateStatusIndicatorRow(expand: true);
            UiMotion.Clear(StatusIndicatorText, UIElement.OpacityProperty);
            StatusIndicatorText.Text = message;
            StatusIndicatorText.Visibility = Visibility.Visible;
            StatusIndicatorText.Opacity = 0;
            UiMotion.Fade(StatusIndicatorText, 1, 120, UiMotion.OutQuad);

        }

    private void ShowPersistentStatusIndicatorWithoutAnimation(string message)
    {
        AnimateStatusIndicatorRow(expand: true);
        UiMotion.Clear(StatusIndicatorText, UIElement.OpacityProperty);
        StatusIndicatorText.Opacity = 1;
        StatusIndicatorText.Text = message;
        StatusIndicatorText.Visibility = Visibility.Visible;
    }

        private void DismissStatusIndicator()
        {
            UiMotion.Stop(StatusIndicatorText);
            if (StatusIndicatorRow != null)
                UiMotion.Stop(StatusIndicatorRow);
            UiMotion.Clear(StatusIndicatorText, UIElement.OpacityProperty);
            StatusIndicatorText.Opacity = 1;
            StatusIndicatorText.Text = string.Empty;
            StatusIndicatorText.Visibility = Visibility.Collapsed;
            if (StatusIndicatorRow != null)
                StatusIndicatorRow.Height = new GridLength(StatusIndicatorExpandedHeight);
        }

        private void AnimateStatusIndicatorRow(bool expand)
        {
            if (StatusIndicatorRow is null) return;
            var target = expand || AiCancelButton.Visibility == Visibility.Visible ? StatusIndicatorExpandedHeight : 0;
            UiMotion.AnimateRowHeight(StatusIndicatorRow, StatusIndicatorRow, StatusIndicatorRow.ActualHeight,
                target, 160);
        }

        internal void ClearFindHighlights()
        {
            _webEditor?.Command("findClear");
        }

        // Save data TO a NoteDocument
        public void SaveToDocument(NoteDocument document)
        {
            ArgumentNullException.ThrowIfNull(document);
            SaveWebEditorDocument(document);
        }

        private static bool AreTagListsEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
        {
            left ??= Array.Empty<string>();
            right ??= Array.Empty<string>();

            if (left.Count != right.Count)
                return false;

            for (var i = 0; i < left.Count; i++)
            {
                if (!string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }

        private static void AppendEditHistoryVersion(
            NoteDocument document,
            string previousContent,
            string? previousFormat = null)
        {
            document.EditHistory ??= new List<NoteEditHistoryEntry>();
            document.EditHistory.Add(new NoteEditHistoryEntry
            {
                Timestamp = DateTime.UtcNow,
                Content = previousContent,
                Format = previousFormat,
                Images = MainViewModel.CloneImageAttachments(document.Images, preserveIds: true)
            });

            if (document.EditHistory.Count > MaxEditHistoryEntries)
            {
                var overflow = document.EditHistory.Count - MaxEditHistoryEntries;
                document.EditHistory.RemoveRange(0, overflow);
            }
        }

        // Initialize auto-save timer
        private void InitializeAutoSave()
        {
            var settings = AppSettingsService.Load();
            _isAutoSaveEnabled = settings.EnableAutoSave;
            _autoSaveIntervalMs = settings.AutoSaveIntervalSeconds * 1000;
            if (_isAutoSaveEnabled) StartAutoSaveTimer();
        }

        private static byte[]? TryExtractPngBytes(IDataObject data)
        {
            // 1. Raw PNG bytes first: browsers and screenshot tools put the PNG on the
            // clipboard, and decoding those bytes preserves the pixels and alpha exactly
            // (the legacy Bitmap/HBitmap conversion can render 32bpp alpha as transparent).
            if (data.GetDataPresent("PNG"))
            {
                var png = data.GetData("PNG") switch
                {
                    byte[] bytes => bytes,
                    MemoryStream memory => memory.ToArray(),
                    Stream stream => CopyToArray(stream),
                    _ => null
                };
                if (png is { Length: > 0 })
                    return png;
            }

            // 2. Raw DIB bytes as a last-resort alpha-safe decode (synthesize a BMP header and
            // let the BmpBitmapDecoder handle the pixel format instead of the HBitmap path).
            if (data.GetDataPresent(DataFormats.Dib))
            {
                var dib = data.GetData(DataFormats.Dib) switch
                {
                    byte[] bytes => bytes,
                    MemoryStream memory => memory.ToArray(),
                    Stream stream => CopyToArray(stream),
                    _ => null
                };
                if (dib is { Length: > 14 } && TryDecodeDibAsBmp(dib) is { } dibImage)
                    return EncodePng(dibImage);
            }

            // 3. The WPF BitmapSource path - the app's own copy and most apps.
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource wpfBitmap)
                return EncodePng(wpfBitmap);

            // 4. The system clipboard's canonical image machinery (handles the HBitmap path).
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } fallback)
                return EncodePng(fallback);

            return null;
        }

        /// <summary>
        /// Decodes a raw DIB (device-independent bitmap, no file header) by wrapping it in a
        /// BITMAPFILEHEADER and running it through the WPF BmpBitmapDecoder - the DIB's own
        /// pixel format and alpha survive, unlike the clipboard HBitmap conversion.
        /// </summary>
        private static BitmapSource? TryDecodeDibAsBmp(byte[] dib)
        {
            try
            {
                if (dib.Length < 14)
                    return null;

                const int fileHeaderSize = 14;
                var bmp = new byte[dib.Length + fileHeaderSize];
                bmp[0] = (byte)'B';
                bmp[1] = (byte)'M';
                BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
                BitConverter.GetBytes(fileHeaderSize).CopyTo(bmp, 10);
                Array.Copy(dib, 0, bmp, fileHeaderSize, dib.Length);

                using var stream = new MemoryStream(bmp);
                var decoder = new BmpBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                return decoder.Frames.Count > 0 ? decoder.Frames[0] : null;
            }
            catch
            {
                return null;
            }
        }

        private static byte[]? EncodePng(BitmapSource source)
        {
            // Convert to straight alpha (Pbgra32) before the PNG encode: a premultiplied source
            // (Bgra32) can render as fully transparent in the resulting image.
            BitmapSource encodeSource = source;
            if (source.Format != PixelFormats.Pbgra32)
            {
                try
                {
                    encodeSource = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
                }
                catch
                {
                    encodeSource = source;
                }
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(encodeSource));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        private static byte[] CopyToArray(Stream stream)
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        private int ResolveEditorIndentSpaceCount()
        {
            var typography = ResolveCurrentSelectionTypography();
            var font = CreateEditorFontFamily(typography.FontFamily);
            var size = NormalizeEditorFontSize(typography.FontSize);
            var space = new FormattedText(" ", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Transparent, VisualTreeHelper.GetDpi(RootGrid).PixelsPerDip);
            return Math.Clamp((int)Math.Round(_indentSize / Math.Max(1, space.WidthIncludingTrailingWhitespace)), 1, MaximumInsertedIndentSpaces);
        }

        // Start the auto-save timer
        private void StartAutoSaveTimer()
        {
            if (_workspaceSave is not null) return;
            if (_isAutoSaveEnabled)
            {
                _autoSaveTimer?.Dispose();

                _autoSaveTimer = new System.Threading.Timer(
                    AutoSaveCallback,
                    null,
                    _autoSaveIntervalMs,
                    _autoSaveIntervalMs);
            }
        }

        // Stop the auto-save timer
        private void StopAutoSaveTimer()
        {
            _autoSaveTimer?.Dispose();
            _autoSaveTimer = null;
        }

        public void SetAutoSaveInterval(int intervalSeconds)
        {
            if (intervalSeconds <= 0)
                return;

            // Update the interval
            _autoSaveIntervalMs = intervalSeconds * 1000;

            // Restart timer with new interval if auto-save is enabled
            if (_isAutoSaveEnabled)
            {
                StartAutoSaveTimer();
            }
        }

        private static void BeginAiGeneration()
        {
            if (Interlocked.Increment(ref _activeAiGenerationCount) == 1)
                AiGenerationStateChanged?.Invoke(null, EventArgs.Empty);
        }

        private static void EndAiGeneration()
        {
            if (Interlocked.Decrement(ref _activeAiGenerationCount) <= 0)
            {
                _activeAiGenerationCount = 0;
                AiGenerationStateChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private bool TemporarilyDisableAutoSaveForAi()
        {
            if (!_isAutoSaveEnabled)
                return false;

            _isAutoSaveEnabled = false;
            StopAutoSaveTimer();
            return true;
        }

        private void RestoreAutoSaveAfterAi(ref bool shouldRestore)
        {
            if (!shouldRestore)
                return;

            shouldRestore = false;
            if (!AppSettingsService.Load().EnableAutoSave)
                return;

            _isAutoSaveEnabled = true;
            StopAutoSaveTimer();
            StartAutoSaveTimer();
        }

        private void AutoSaveCallback(object? state)
        {
            // Switch to the UI thread asynchronously. This runs on a System.Threading.Timer
            // thread; a synchronous Invoke from here while a modal dialog is open throws
            // "Dispatcher processing has been suspended, but messages are still being processed".
            try
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    if (!_isDisposed && !_webEditorFailed && _isAutoSaveEnabled && _currentDocument != null && HasContentChanged())
                        PerformAutoSave();
                });
            }
            catch
            {
                // Application may be shutting down (dispatcher closing) - nothing to save.
            }
        }

        // Check if content has changed since last save. Tags-panel open/closed is excluded from
        // HasUnsavedChanges (toggling it shouldn't trigger the close-confirmation prompt) but
        // still needs to reach disk eventually - included here instead so it rides the next
        // natural autosave tick rather than forcing an immediate synchronous full-store rewrite
        // (and its visible "saved" flash) on every single toggle click.
        private bool HasContentChanged()
        {
            return HasUnsavedChanges() || _isTagsPanelOpen != _lastSavedTagsPanelOpen;
        }

        private bool HasUnsavedChanges()
        {
            if (_isLoadingDocument)
                return false;

            var currentSnapshot = GetEditorSnapshot();
            return !string.Equals(currentSnapshot, _lastSavedSnapshot, StringComparison.Ordinal);
        }

        private void MarkCurrentStateSaved()
        {
            _lastSavedEditorChangeVersion = _editorChangeVersion;
            _lastSavedSnapshot = GetEditorSnapshot();
            _lastSavedTagsPanelOpen = _isTagsPanelOpen;
            UpdateEditedIndicator();
        }

        private void UpdateEditedIndicator()
        {
            WorkspaceStateChanged?.Invoke();
            if (_workspaceOwner is not null && !_workspaceActive) return;
            if (_isLoadingDocument || EditedIndicatorText is null)
                return;

            EditedIndicatorText.SetEdited(HasUnsavedChanges());
        }

        private string GetEditorSnapshot()
        {
            return string.Join(
                '\u001F',
                TitleTextBox.Text,
                string.Join('\u001E', ParseTags(TagsTextBox.Text)),
                GetPrimaryFontFamily(_editorFontFamily.Source),
                _editorFontSize.ToString(CultureInfo.InvariantCulture),
                _editorChangeVersion.ToString(CultureInfo.InvariantCulture));
        }

        private string GetEditorAiText()
        {
            return WebEditorAiText();
        }

        // Perform auto-save
        private void PerformAutoSave()
        {
            if (_webEditorFailed) return;
            try
            {
                if (_currentDocument != null)
                {
                    // Save to document
                    SaveToDocument(_currentDocument);

                    // A status reports the confirmed write, rather than a queued background save.
                    if (Application.Current.MainWindow?.DataContext is MainViewModel mainVm)
                    {
                        mainVm.RefreshTagFiltersAfterNoteEdit();
                        if (!mainVm.TrySaveNotes()) { ReportWorkspaceSaveFailure(); return; }
                    }

                    // Cosmetic wrap/spell-check work does not advance the authored revision.
                    // Acknowledge this write now, before a subsequent user edit can arrive.
                    MarkCurrentStateSaved();
                    _lastAutoSaveTime = DateTime.Now;
                    DocumentAutoSaved?.Invoke(_currentDocument);
                    if (Application.Current.MainWindow?.DataContext is MainViewModel) ShowAutoSaveIndicator();
                }
            }
            catch (Exception ex)
            {
                // Don't disturb the user during auto-save; log for later diagnosis instead.
                CrashLog.Append("AutoSave", ex);
                ReportWorkspaceSaveFailure();
            }
        }

        // Show visual auto-save indicator beside the title (same slot as Edited).
        private void ShowAutoSaveIndicator()
        {
            EditedIndicatorText?.ShowSaved(UpdateEditedIndicator);
        }

        public void ReportWorkspaceSaveFailure() => EditedIndicatorText?.ShowFailure();

        // Enable/disable auto-save
        public void SetAutoSaveEnabled(bool enabled)
        {
            _isAutoSaveEnabled = enabled;

            if (enabled)
            {
                StartAutoSaveTimer();
            }
            else
            {
                StopAutoSaveTimer();
            }

            // Save preference to app settings
            var settings = AppSettingsService.Load();
            settings.EnableAutoSave = enabled;
            AppSettingsService.Save(settings);
        }

        // Check if auto-save is enabled
        public bool IsAutoSaveEnabled() => _isAutoSaveEnabled;

        // Set the current document being edited
        public void SetCurrentDocument(NoteDocument document)
        {
            _currentDocument = document;
            ApplyAiReviewNoticeVisibility();
            MarkCurrentStateSaved();
        }

        private void ExportPdfButton_Click(object sender, RoutedEventArgs e)
        {
            _ = ExportWebPdfAsync();
        }

        private void ExportTextMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ExportFile(
                "ExportTextDialogFilter",
                ".txt",
                path => NoteFileService.SavePlainText(path, GetContentTextForFileExport()));
        }

        private void ExportRtfMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _ = ExportWebRichTextAsync();
        }

        private void ExportNotePackageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _ = ExportWebPackageAsync();
        }

        private void ExportFile(string filterResourceKey, string defaultExtension, Action<string> saveAction)
        {
            try
            {
                if (!TryChooseExportPath(filterResourceKey, defaultExtension, out var path))
                    return;

                saveAction(path);

                ModernMessageBox.Show(
                    LocalizationService.GetString("ExportComplete"),
                    LocalizationService.GetString("Success"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("FailedToExport")}\n\n{ex.Message}",
                    LocalizationService.GetString("ExportError"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private bool TryChooseExportPath(string filterResourceKey, string defaultExtension, out string path)
        {
            var fallbackTitle = LocalizationService.GetString("NewNoteTitle");
            var dialog = new SaveFileDialog
            {
                AddExtension = true,
                DefaultExt = defaultExtension,
                FileName = NoteFileService.CreateSafeFileName(TitleTextBox.Text, fallbackTitle),
                Filter = LocalizationService.GetString(filterResourceKey),
                Title = LocalizationService.GetString("Export")
            };

            if (dialog.ShowDialog(GetDialogOwnerWindow()) == true)
            {
                path = dialog.FileName;
                return true;
            }

            path = string.Empty;
            return false;
        }

        private string GetContentTextForFileExport()
        {
            return WebEditorExportText();
        }

        private static List<string> ParseTags(string? rawTags)
        {
            if (string.IsNullOrWhiteSpace(rawTags))
                return new List<string>();

            return rawTags
                .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries)
                .Select(tag => tag.Trim())
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void UndoButton_Click(object sender, RoutedEventArgs e)
        {
            SendWebEditorCommand("undo");
        }

        private void RedoButton_Click(object sender, RoutedEventArgs e)
        {
            SendWebEditorCommand("redo");
        }

        private void EditHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDocument == null)
                return;

            if (_currentDocument.EditHistory == null || _currentDocument.EditHistory.Count == 0)
            {
                ModernMessageBox.Show(
                    LocalizationService.GetString("NoEditHistory"),
                    LocalizationService.GetString("EditHistoryTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var dialog = new EditHistoryWindow(_currentDocument.EditHistory)
            {
                Owner = GetDialogOwnerWindow()
            };

            if (dialog.ShowDialog() != true || dialog.SelectedVersion == null)
                return;

            if (!ApplyWebEditorContent(dialog.SelectedVersion.Content, dialog.SelectedVersion.Format, dialog.SelectedVersion.Images ?? _currentDocument.Images)) return;
            if (_workspaceSave is not null)
            {
                if (_workspaceSave()) ShowStatusIndicator(LocalizationService.GetString("VersionRestored"));
                return;
            }
            SaveToDocument(_currentDocument);
            MarkCurrentStateSaved();

            if (Application.Current.MainWindow?.DataContext is MainViewModel mainVm)
            {
                mainVm.SaveNotes();
            }

            DocumentAutoSaved?.Invoke(_currentDocument);
            ShowStatusIndicator(LocalizationService.GetString("VersionRestored"));
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_workspaceSave is not null) { _workspaceSave(); return; }
            _allowCloseWithoutPrompt = true;
            if (!SaveCurrentDocument()) { _allowCloseWithoutPrompt = false; return; }

            // Close the window after saving
            if (_isHostedInTab)
                CloseRequested?.Invoke(this);
            else
                Close();
        }

        private bool SaveCurrentDocument()
        {
            if (_workspaceSave is not null) return _workspaceSave();
            if (_currentDocument == null)
                return true;

            try
            {
                SaveToDocument(_currentDocument);
                if (Application.Current.MainWindow?.DataContext is MainViewModel mainVm)
                {
                    mainVm.RefreshTagFiltersAfterNoteEdit();
                    if (!mainVm.TrySaveNotes()) { ReportWorkspaceSaveFailure(); return false; }
                }
                MarkCurrentStateSaved();
                ShowAutoSaveIndicator();
                DocumentAutoSaved?.Invoke(_currentDocument);
                return true;
            }
            catch (Exception ex)
            {
                CrashLog.Append("SaveNote", ex);
                ReportWorkspaceSaveFailure();
                return false;
            }
        }

        private bool ApplyContentToEditor(string? content, string? format = null)
        {
            return ApplyWebEditorContent(content, format);
        }

        private void ShowStatusIndicator(string message)
        {
            ShowPersistentStatusIndicator(message);

            UiMotion.Run(
                StatusIndicatorText,
                new[]
                {
                    UiMotion.Track(
                        800,
                        UiMotion.OutQuad,
                        1,
                        0,
                        value => StatusIndicatorText.Opacity = value,
                        () =>
                        {
                            StatusIndicatorText.Visibility = Visibility.Collapsed;
                            StatusIndicatorText.Text = string.Empty;
                            AnimateStatusIndicatorRow(expand: false);
                        },
                        startDelayMs: 1150)
                });
        }

        private void FontSettings_Click(object sender, RoutedEventArgs e)
        {
            SetFontPanelOpen(!_isFontPanelOpen, animate: true);
            UpdateFontButtonText();
        }

        private void SetFontPanelOpen(bool isOpen, bool animate, bool persist = true)
        {
            _isFontPanelOpen = isOpen;
            if (persist)
            {
                SaveEditorFontPanelPreference(isOpen);
                PersistCurrentDocumentEditorUiState();
            }

            UpdateEditorToolButtonStates();

            if (isOpen)
                SyncFontSelectorsFromSelection();

            if (!animate)
            {
                UiMotion.AnimateLayoutReveal(FontPanel, isOpen, animate: false, row: FontPanelRow);
                FontPanelRow.Height = isOpen ? GridLength.Auto : new GridLength(0);
                return;
            }

            if (isOpen)
                FontPanel.Visibility = Visibility.Visible;

            AnimateCollapsingRow(
                FontPanelRow,
                FontPanel,
                isOpen,
                () =>
                {
                    if (!_isFontPanelOpen)
                        FontPanel.Visibility = Visibility.Collapsed;
                },
                onExpanded: () =>
                {
                    if (_isFontPanelOpen)
                    {
                        UiMotion.Clear(FontPanelRow, RowDefinition.HeightProperty);
                        FontPanelRow.Height = GridLength.Auto;
                    }
                });
        }

        private void TagsPanelToggleButton_Click(object sender, RoutedEventArgs e)
            // persist: false - the click-driven immediate SaveNotes() rewrite was the expensive/
            // visible "auto-saving" trigger; HasContentChanged() now picks this up on the next
            // natural autosave tick instead (see its comment).
            => SetTagsPanelOpen(!_isTagsPanelOpen, animate: true, persist: false);

        private void SetTagsPanelOpen(bool isOpen, bool animate, bool persist = true)
        {
            _isTagsPanelOpen = isOpen;
            if (persist) PersistCurrentDocumentEditorUiState();
            UpdateEditorToolButtonStates();
            UiMotion.AnimateLayoutReveal(TagsPanel, isOpen, animate: animate);
        }

        /// <summary>Opens the same dialog for both a plain web link and a link to another note in
        /// this app - the two share all their insertion/click mechanics, only the resulting Uri's
        /// scheme differs.</summary>
        private void InsertLinkButton_Click(object sender, RoutedEventArgs e)
        {
            _ = EditWebLinkAsync(existing: false);
        }

        private static IReadOnlyList<NoteCardViewModel> ResolveNoteLinkOptions()
        {
            if (Application.Current.MainWindow?.DataContext is not MainViewModel mainViewModel)
                return Array.Empty<NoteCardViewModel>();

            return mainViewModel.Notes;
        }

        private void ActivateHyperlink(Hyperlink hyperlink)
        {
            try
            {
                var uri = hyperlink.NavigateUri;
                if (uri is null)
                    return;

                if (string.Equals(uri.Scheme, InternalNoteLinkScheme, StringComparison.OrdinalIgnoreCase))
                {
                    NavigateToInternalNote(uri);
                    return;
                }

                Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                CrashLog.Append("ActivateHyperlink", ex);
            }
        }

        /// <summary>A link to a trashed or deleted note resolves to null via FindNoteById (which
        /// only searches the active Notes collection) and no-ops here by design - but a dead click
        /// otherwise looks like a bug, so this surfaces a brief status message instead of staying
        /// fully silent.</summary>
        private void NavigateToInternalNote(Uri uri)
        {
            if (!Guid.TryParse(uri.Host, out var targetId))
                return;

            if (Application.Current.MainWindow is not MainWindow mainWindow || mainWindow.DataContext is not MainViewModel mainViewModel)
                return;

            var targetNote = mainViewModel.FindNoteById(targetId);
            if (targetNote is null)
            {
                ShowStatusIndicator(LocalizationService.GetString("InsertLinkTargetNoteMovedToTrash"));
                return;
            }

            mainWindow.OpenNoteById(mainViewModel, targetId);
        }
        private void InsertTableButton_Click(object sender, RoutedEventArgs e)
        {
            OpenWebTableTools();
        }

        private void OpenTableSizePicker()
        {
            TableSizePickerGrid.Select(DefaultInsertedTableRows, DefaultInsertedTableColumns, animate: false);
            TableSizePickerPopup.IsOpen = true;
        }

        private void TableSizePickerPopup_Opened(object? sender, EventArgs e) => TableSizePickerGrid.Focus();

        private void TableSizePicker_SelectionChanged(object? sender, EventArgs e)
            => TableSizePickerLabel.Text = TableSizePickerGrid.SelectionLabel;

        private void TableSizePicker_InsertRequested(object? sender, EventArgs e)
        {
            var rows = TableSizePickerGrid.Rows;
            var columns = TableSizePickerGrid.Columns;
            TableSizePickerPopup.IsOpen = false;
            InsertTableOfSize(rows, columns);
        }

        private void TableSizePicker_DismissRequested(object? sender, EventArgs e)
        {
            TableSizePickerPopup.IsOpen = false;
            InsertTableButton.Focus();
        }

        private void InsertTableOfSize(int rows, int columns)
        {
            WebTableCommand("insert", new System.Text.Json.Nodes.JsonObject { ["rows"] = rows, ["columns"] = columns });
        }

        private static void OpenButtonContextMenu(Button button)
        {
            if (button.ContextMenu == null)
                return;

            UiMotion.OpenContextMenu(button.ContextMenu, button);
        }

        private void ListBulletDiscMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Disc);

        private void ListBulletCircleMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Circle);

        private void ListBulletSquareMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Square);

        private void ListNumberDecimalMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Decimal);

        private void ListNumberLowerLatinMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.LowerLatin);

        private void ListNumberUpperRomanMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.UpperRoman);


        private static void SaveEditorFontPanelPreference(bool isOpen)
        {
            var settings = AppSettingsService.Load();
            settings.IsEditorFontPanelOpen = isOpen;
            AppSettingsService.Save(settings);
        }

        private void ConvertAiReviewNotice_Dismissed(object sender, RoutedEventArgs e)
        {
            if (_currentDocument is null)
            {
                _aiReviewNoticeDismissedWithoutDocument = true;
            }
            else
            {
                _currentDocument.AiReviewNoticeDismissed = true;
                if (Application.Current?.MainWindow?.DataContext is MainViewModel mainViewModel)
                {
                    if (_workspaceSave is not null && mainViewModel.Notes.FirstOrDefault(n => n.Document.Id == _currentDocument.Id) is { } note)
                        note.Document.AiReviewNoticeDismissed = true;
                    mainViewModel.SaveNotes();
                }
            }

            ApplyAiReviewNoticeVisibility();
        }

        private void ApplyAiReviewNoticeVisibility()
        {
            if (ConvertAiReviewMenuItem is null || ConvertAiReviewSeparator is null)
                return;

            var dismissed = _currentDocument?.AiReviewNoticeDismissed == true
                || (_currentDocument is null && _aiReviewNoticeDismissedWithoutDocument);
            var visibility = dismissed ? Visibility.Collapsed : Visibility.Visible;
            ConvertAiReviewMenuItem.Visibility = visibility;
            ConvertAiReviewSeparator.Visibility = visibility;
        }

        private void PersistCurrentDocumentEditorUiState()
        {
            if (_currentDocument == null)
                return;

            _currentDocument.IsEditorFontPanelOpen = _isFontPanelOpen;
            _currentDocument.IsEditorTagsPanelOpen = _isTagsPanelOpen;
            _currentDocument.IsWordWrapEnabled = _isWordWrapEnabled;
            _lastSavedTagsPanelOpen = _isTagsPanelOpen;

            if (Application.Current.MainWindow?.DataContext is MainViewModel mainViewModel)
                mainViewModel.SaveNotes();
        }

        private void OpenFromFileButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Filter = LocalizationService.GetString("OpenFileDialogFilter");
            if (dlg.ShowDialog() != true)
                return;

            var path = dlg.FileName;
            try
            {
                if (NoteFileService.IsNotePackagePath(path))
                {
                    if (!ImportNotePackageIntoEditor(NoteFileService.LoadNotePackage(path))) return;
                }
                else
                {
                    if (!ApplyContentToEditor(NoteFileService.LoadEditorContentFromFile(path))) return;
                }

                ApplyEditorTextLayout();
                MarkEditorContentChanged();
                UpdateEditedIndicator();
                UpdateCounter();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(
                    $"{LocalizationService.GetString("FailedToOpenFile")}\n\n{ex.Message}",
                    LocalizationService.GetString("Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private bool ImportNotePackageIntoEditor(NoteDocument document)
        {
            if (_isWebEditorLoading || _protectedWebContent || _webEditor is not { IsReady: true }) return false;
            var read = NoteContentReader.Read(document);
            if (read.Document is null) { ShowStatusIndicator(LocalizationService.GetString("WebEditorUnsupportedReplacement")); return false; }
            NotePackageMedia.Materialize(document, WebEditorHost.MediaDirectory);
            if (!ApplyWebEditorContent(document.Content, document.ContentFormat, document.Images)) return false;
            TitleTextBox.Text = document.Title;
            TagsTextBox.Text = string.Join(", ", document.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()));
            _editorFontFamily = CreateEditorFontFamily(document.FontFamily);
            _editorFontSize = NormalizeEditorFontSize(document.FontSize);
            _isWordWrapEnabled = document.IsWordWrapEnabled ?? _isWordWrapEnabled;
            SyncWebLineSpacing(read.Document);
            SetFontPanelOpen(document.IsEditorFontPanelOpen ?? _isFontPanelOpen, animate: false);
            SetTagsPanelOpen(document.IsEditorTagsPanelOpen ?? false, animate: false);
            SyncFontSelectorsFromSelection();
            PostWebEditorOptions();
            if (_currentDocument is not null) _currentDocument.SourceContentHash = document.SourceContentHash ?? NoteContentReader.Hash(document.Content);
            if (NotePackageMedia.Missing(document, WebEditorHost.MediaDirectory) > 0) ShowStatusIndicator(LocalizationService.GetString("NotePasteMissingPictures"));
            return true;
        }

        private async void InsertPictureButton_Click(object sender, RoutedEventArgs e)
        {
            await InsertWebPictureAsync();
        }

        private void UpdateInsertCaptionAvailability()
        {
            if (InsertCaptionButton is not null) UpdateWebPictureToolbar();
        }

        private void InsertCaptionButton_Click(object sender, RoutedEventArgs e)
        {
            _ = WebPictureActionAsync("caption");
        }

        private async void InsertSketchButton_Click(object sender, RoutedEventArgs e)
        {
            await OpenWebSketchAsync();
        }

        private void PaintSelectedImage_Click(object sender, RoutedEventArgs e)
        {
            _ = WebPictureActionAsync("paint");
        }

        private double _zoomLevel = 1.0;

        private void ZoomInButton_Click(object sender, RoutedEventArgs e)
        {
            _zoomLevel += 0.1;
            ApplyZoom();
        }

        private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
        {
            _zoomLevel -= 0.1;
            ApplyZoom();
        }

        private void ZoomResetButton_Click(object sender, RoutedEventArgs e)
        {
            _zoomLevel = 1.0;
            ApplyZoom();
        }

        private void ApplyZoom()
        {
            _zoomLevel = Math.Clamp(_zoomLevel, 0.5, 3.0);
            PostWebEditorOptions();
            UpdateEditorToolButtonStates();
        }
        private bool _isWordWrapEnabled = true;

        private void ToggleWordWrap_Click(object sender, RoutedEventArgs e)
        {
            _isWordWrapEnabled = !_isWordWrapEnabled;
            PersistCurrentDocumentEditorUiState();
            ApplyEditorTextLayout();
        }

        internal sealed record FindReplaceResult(
            bool Found,
            int MatchCount,
            int ActiveIndex,
            bool Wrapped,
            int ReplacedCount)
        {
            public static FindReplaceResult Empty { get; } = new(false, 0, -1, false, 0);
        }


        private bool _windowMotionRegistered;


        private sealed class AiModelDownloadException : Exception
        {
            public AiModelDownloadException(string message, Exception innerException)
                : base(message, innerException)
            {
            }
        }

    }
}
