using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Scriblucent.Views
{
    /// <summary>Settings: one page of choices at a time, each choice a row (SettingRow). Everything here
    /// is kept the moment it is chosen.</summary>
    public partial class SettingsPanel : UserControl
    {
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Scriblucent.Controls.GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

        /// <summary>A dictionary, here or still to be downloaded.</summary>
        private sealed class DownloadItem : ViewModelBase
        {
            private string? _progress;
            private bool _isDownloaded;
            public required string Key { get; init; }
            public required string Name { get; init; }
            public bool IsDownloaded { get => _isDownloaded; set { if (SetProperty(ref _isDownloaded, value)) Tell(); } }
            /// <summary>How its download goes; null when there is none.</summary>
            public string? Progress { get => _progress; set { if (SetProperty(ref _progress, value)) Tell(); } }
            public string State => _progress ?? Text(_isDownloaded ? "AiToolsDownloaded" : "AiToolsNotDownloaded");
            public bool CanChange => _progress is null;
            private void Tell() { OnPropertyChanged(nameof(State)); OnPropertyChanged(nameof(CanChange)); }
        }

        private readonly OverlayPanelAnimator _overlayAnimator;
        private bool _isApplyingSettings;
        private static readonly int[] RecentItemsLimits = [5, 10, 15, 20, 30, 50];
        private static readonly double[] DefaultNoteFontSizes = [8, 9, 10, 11, 12, 14, 15, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];
        private static readonly double[] DefaultNoteLineSpacings = [1.0, 1.15, 1.5, 2.0];
        private static readonly double[] DefaultNoteIndentSizes = [24, 48, 72, 96, 120, 144];
        private static readonly string[] PreferredTemplateFonts =
        [
            "Calibri", "Aptos", "Segoe UI", "Arial", "Times New Roman", "Verdana", "Tahoma",
            "Georgia", "Trebuchet MS", "Cambria", "Garamond", "Consolas", "Courier New"
        ];
        private static List<string>? _templateFontNames;
        private static Task<List<string>>? _templateFontNamesTask;
        private bool _isLoadingTemplateFonts;
        private bool _isDownloading;
        private bool _isCheckingForUpdates;
        private readonly ObservableCollection<DownloadItem> _languages = new();
        public AppUpdateCoordinator? Updates => (Application.Current as App)?.Updates;

        private static string Text(string key) => LocalizationService.GetString(key);

        public SettingsPanel()
        {
            InitializeComponent();
            UiMotion.ConfigurePopupsForElement(this);
            _overlayAnimator = OverlayPanelAnimator.Bind(this, OverlayDim, PanelMotionHost, BackdropSnapshot, ScrimHost, HideAnimated);
            AiModels.Chosen += () => Change(settings => settings.AiModelKey = AiModels.Picked.Key);
            AiToolsSection.IsVisibleChanged += (_, _) => { if (AiToolsSection.IsVisible) FillWhatAiRunsOn(); };
            SpellCheckLanguagesList.ItemsSource = _languages;
            LocalizationProvider.Instance.PropertyChanged += LocalizationProvider_PropertyChanged;
            ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
            if (Updates is { } updates) updates.PropertyChanged += Updates_PropertyChanged;
            Unloaded += (_, _) =>
            {
                LocalizationProvider.Instance.PropertyChanged -= LocalizationProvider_PropertyChanged;
                ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
                if (Updates is { } known) known.PropertyChanged -= Updates_PropertyChanged;
            };
        }

        private void ThemeManager_ThemeChanged(object? sender, EventArgs e)
        {
            if (Visibility != Visibility.Visible || _overlayAnimator.IsClosing)
                return;

            // Wait for theme brushes and layout, then request a fresh bounded snapshot.
            Dispatcher.BeginInvoke(() =>
            {
                if (Visibility != Visibility.Visible || _overlayAnimator.IsClosing)
                    return;

                Window.GetWindow(this)?.UpdateLayout();
                _overlayAnimator.RefreshBackdrop();
            }, DispatcherPriority.ApplicationIdle);
        }

        /// <summary>What is put into words here, said again in the new language.</summary>
        private void LocalizationProvider_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Item[]" && Visibility == Visibility.Visible) Fill();
        }

        /// <summary>Filled before it shows; only the list of installed fonts, which can take long, comes after.</summary>
        public void ShowAnimated()
        {
            Fill();
            (DataContext as MainViewModel)?.RefreshActivityStats();
            _overlayAnimator.Show(
                () => Dispatcher.BeginInvoke(() => { _ = PopulateTemplateFontNamesAsync(); }, DispatcherPriority.ApplicationIdle),
                backdropOwner: Window.GetWindow(this));
        }

        /// <summary>Opens where the update waits.</summary>
        public void ShowUpdatesSection() => DataTab.IsChecked = true;

        public void HideAnimated() => _overlayAnimator.Hide();
        private void CloseButton_Click(object sender, RoutedEventArgs e) => HideAnimated();
        private void OverlayDim_MouseDown(object sender, MouseButtonEventArgs e) => HideAnimated();

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            Behaviors.SmoothScrollBehavior.CancelTarget(SettingsScrollViewer);
            SettingsScrollViewer.ScrollToTop();
            if (MotionPolicy.Quality == MotionQuality.Off) return;
            Sections.Opacity = 0;
            UiMotion.Fade(Sections, 1, MotionTokens.Navigation);
        }

        /// <summary>Changes the kept settings, unless the page is only being filled from them.</summary>
        private void Change(Action<AppSettings> change)
        {
            if (_isApplyingSettings) return;
            var settings = AppSettingsService.Load();
            change(settings);
            AppSettingsService.Save(settings);
        }

        private void Fill()
        {
            var settings = AppSettingsService.Load();
            var wasApplying = _isApplyingSettings;
            _isApplyingSettings = true;
            try
            {
                SelectComboBoxItemByTag(MeasurementUnitSystemBox, AppSettings.NormalizeMeasurementUnitSystem(settings.MeasurementUnitSystem), AppSettings.UnitSystemSystem);
                MotionPreferenceBox.SelectedIndex = (int)(settings.AnimationPreference ?? (settings.ReduceAnimations ? MotionPreference.Reduced : MotionPreference.Full));

                PopulateDefaultNoteTemplate(settings);
                AutoFormatListsCheckBox.IsChecked = settings.AutoFormatLists;
                MarkdownShortcutsCheckBox.IsChecked = settings.MarkdownShortcuts;
                PagesPeekOnEdgeCheckBox.IsChecked = settings.PagesPeekOnEdge;
                SelectComboBoxItemByTag(DefaultPasteModeBox, settings.DefaultPasteMode.ToString(), nameof(EditorPasteMode.KeepFormatting));

                EnableAiFeaturesCheckBox.IsChecked = settings.EnableAiFeatures;
                RepairLettersCheckBox.IsChecked = settings.RepairLettersForAi;
                if (AiToolsSection.IsVisible) FillWhatAiRunsOn();
                if (!_isDownloading) LoadLanguages();

                var recent = AppSettings.NormalizeRecentItemsLimit(settings.RecentItemsLimit);
                FillNumbers(RecentItemsLimitBox, RecentItemsLimits.Append(recent), recent, count => LocalizationService.Count("RecentItemsCount", count));
                EnableSpellCheckCheckBox.IsChecked = settings.EnableSpellCheck;

                SelectComboBoxItemByTag(FlashcardSchedulingAlgorithmBox, settings.FlashcardSchedulingAlgorithm.ToString(), nameof(SpacedRepetitionAlgorithm.Sm2));
                var volume = Math.Clamp(settings.FlashcardAudioVolumePercent, AppSettings.MinFlashcardAudioVolumePercent, AppSettings.MaxFlashcardAudioVolumePercent);
                FillNumbers(FlashcardAudioVolumeBox, Enumerable.Range(0, 11).Select(step => step * 10).Append(volume), volume, percent => $"{percent}%");

                CheckForUpdatesOnStartupCheckBox.IsChecked = settings.CheckForUpdatesOnStartup;
                EnableDiagnosticLoggingCheckBox.IsChecked = settings.EnableDiagnosticLogging;
                EnableAiContentDiagnosticsCheckBox.IsChecked = settings.EnableAiContentDiagnostics;
                RefreshUpdateStatus();
                ShowLastBackup();
                ShowAiFeatures(animate: false);
            }
            finally { _isApplyingSettings = wasApplying; }
        }

        /// <summary>Filled when its tab comes into view: asking for the graphics cards the first time takes
        /// tens of milliseconds, which opening the panel must not wait for.</summary>
        private void FillWhatAiRunsOn()
        {
            var wasApplying = _isApplyingSettings;
            _isApplyingSettings = true;
            try
            {
                AiModels.Picked = AiModel.Find(AppSettingsService.Load().AiModelKey) ?? AiModel.All.FirstOrDefault(AiModelFiles.IsHere) ?? AiModel.Suggested(AiComputer.Here);
                ListWhereAiRuns();
            }
            finally { _isApplyingSettings = wasApplying; }
        }

        private static void FillNumbers(ComboBox box, IEnumerable<int> numbers, int chosen, Func<int, string> words)
        {
            box.Items.Clear();
            foreach (var number in numbers.Distinct().Order())
                box.Items.Add(new ComboBoxItem { Tag = number, Content = words(number), IsSelected = number == chosen });
        }

        private static string? GetComboItemTag(object? item)
        {
            return item switch
            {
                ComboBoxItem comboBoxItem => comboBoxItem.Tag?.ToString(),
                _ => null
            };
        }

        private static void SelectComboBoxItemByTag(ComboBox comboBox, string? tag, string fallbackTag)
        {
            var selectedTag = string.IsNullOrWhiteSpace(tag) ? fallbackTag : tag;
            if (TrySelectComboItem(comboBox, selectedTag))
                return;

            TrySelectComboItem(comboBox, fallbackTag);
        }

        private static bool TrySelectComboItem(ComboBox comboBox, string tag)
        {
            foreach (var item in comboBox.Items)
            {
                if (!string.Equals(GetComboItemTag(item), tag, StringComparison.OrdinalIgnoreCase))
                    continue;

                comboBox.SelectedItem = item;
                return true;
            }

            return false;
        }

        // Appearance

        private void MeasurementUnitSystemBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isApplyingSettings || MeasurementUnitSystemBox.SelectedItem is not ComboBoxItem item) return;
            var selected = AppSettings.NormalizeMeasurementUnitSystem(item.Tag?.ToString());
            Change(settings => settings.MeasurementUnitSystem = selected);
            RefreshOpenEditorMeasurementUnits(selected);
            PopulateDefaultNoteTemplate(AppSettingsService.Load());
        }

        private static void RefreshOpenEditorMeasurementUnits(string unitSystem)
        {
            foreach (var window in Application.Current.Windows.OfType<Window>())
            {
                switch (window)
                {
                    case NoteEditorWindow editorWindow:
                        editorWindow.ApplyMeasurementUnitSystemPreference(unitSystem);
                        break;
                    case EditorWorkspaceWindow tabsWindow:
                        tabsWindow.ApplyMeasurementUnitSystemPreference(unitSystem);
                        break;
                }
            }
        }

        private void MotionPreferenceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isApplyingSettings || MotionPreferenceBox.SelectedIndex < 0) return;
            var preference = (MotionPreference)MotionPreferenceBox.SelectedIndex;
            Change(settings => { settings.AnimationPreference = preference; settings.ReduceAnimations = preference != MotionPreference.Full; });
            ReducedMotionPreferences.Configure(preference);
            ReducedMotionPreferences.Refresh();
        }

        // Note editor

        private void DefaultNoteTemplate_SelectionChanged(object sender, SelectionChangedEventArgs e) => SaveDefaultNoteTemplate();
        private void AutoFormatListsCheckBox_Changed(object sender, RoutedEventArgs e) => Change(settings => settings.AutoFormatLists = AutoFormatListsCheckBox.IsChecked == true);
        private void MarkdownShortcutsCheckBox_Changed(object sender, RoutedEventArgs e) => Change(settings => settings.MarkdownShortcuts = MarkdownShortcutsCheckBox.IsChecked == true);
        private void PagesPeekOnEdgeCheckBox_Changed(object sender, RoutedEventArgs e) => Change(settings => settings.PagesPeekOnEdge = PagesPeekOnEdgeCheckBox.IsChecked == true);
        private void DefaultPasteModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Enum.TryParse<EditorPasteMode>(GetComboItemTag(DefaultPasteModeBox.SelectedItem), out var mode)) Change(settings => settings.DefaultPasteMode = mode);
        }

        private void PopulateDefaultNoteTemplate(AppSettings settings)
        {
            if (DefaultNoteFontFamilyBox is null)
                return;

            var wasApplying = _isApplyingSettings;
            _isApplyingSettings = true;
            try
            {
                if (DefaultNoteFontFamilyBox.Items.Count == 0)
                {
                    // Useful choices are immediate; discovering every installed font can be
                    // slow on a cold system and must not block all input when Settings opens.
                    foreach (var fontName in PreferredTemplateFonts)
                        DefaultNoteFontFamilyBox.Items.Add(new ComboBoxItem { Content = fontName });
                }

                var font = string.IsNullOrWhiteSpace(settings.PreferredFontFamily) ? "Calibri" : settings.PreferredFontFamily;
                SelectOrInsertComboContent(DefaultNoteFontFamilyBox, font);

                if (DefaultNoteFontSizeBox.Items.Count == 0)
                {
                    foreach (var size in DefaultNoteFontSizes)
                        DefaultNoteFontSizeBox.Items.Add(new ComboBoxItem { Content = FormatTemplateNumber(size), Tag = size });
                }

                var fontSize = settings.StartingFontSize;
                SelectOrInsertComboTag(DefaultNoteFontSizeBox, fontSize, FormatTemplateNumber(fontSize));

                if (DefaultNoteLineSpacingBox.Items.Count == 0)
                {
                    foreach (var spacing in DefaultNoteLineSpacings)
                        DefaultNoteLineSpacingBox.Items.Add(new ComboBoxItem { Content = FormatTemplateNumber(spacing), Tag = spacing });
                }

                var lineSpacing = settings.StartingLineSpacing;
                SelectOrInsertComboTag(DefaultNoteLineSpacingBox, lineSpacing, FormatTemplateNumber(lineSpacing));

                var indent = settings.PreferredIndentSize > 0 ? settings.PreferredIndentSize : 48;
                DefaultNoteIndentBox.Items.Clear();
                foreach (var step in DefaultNoteIndentSizes)
                {
                    DefaultNoteIndentBox.Items.Add(new ComboBoxItem
                    {
                        Content = FormatTemplateIndent(step, settings.MeasurementUnitSystem),
                        Tag = step
                    });
                }

                SelectOrInsertComboTag(DefaultNoteIndentBox, indent, FormatTemplateIndent(indent, settings.MeasurementUnitSystem));
            }
            finally
            {
                _isApplyingSettings = wasApplying;
            }
        }

        private void SaveDefaultNoteTemplate()
        {
            if (_isApplyingSettings
                || DefaultNoteFontFamilyBox?.SelectedItem is not ComboBoxItem fontItem
                || DefaultNoteFontSizeBox?.SelectedItem is not ComboBoxItem sizeItem
                || DefaultNoteLineSpacingBox?.SelectedItem is not ComboBoxItem spacingItem
                || DefaultNoteIndentBox?.SelectedItem is not ComboBoxItem indentItem)
                return;

            Change(settings =>
            {
                settings.PreferredFontFamily = fontItem.Content?.ToString() ?? "Calibri";
                settings.NewNoteFontSize = TemplateTag(sizeItem, 15);
                settings.NewNoteLineSpacing = TemplateTag(spacingItem, 1.5);
                settings.PreferredIndentSize = TemplateTag(indentItem, 48);
            });
            if (Application.Current?.MainWindow?.DataContext is MainViewModel mainViewModel)
                mainViewModel.Notes.ForgetTemplate();
        }

        private async Task PopulateTemplateFontNamesAsync()
        {
            if (_isLoadingTemplateFonts || DefaultNoteFontFamilyBox is null) return;
            _isLoadingTemplateFonts = true;
            try
            {
                _templateFontNamesTask ??= Task.Run(TemplateFontNames);
                var names = await _templateFontNamesTask;
                if (!IsLoaded || !IsVisible || _overlayAnimator.IsClosing) return;
                var present = DefaultNoteFontFamilyBox.Items.OfType<ComboBoxItem>()
                    .Select(item => item.Content?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var batch in names.Where(name => !present.Contains(name)).Chunk(24))
                {
                    if (!IsLoaded || !IsVisible || _overlayAnimator.IsClosing) break;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!IsLoaded || !IsVisible || _overlayAnimator.IsClosing) return;
                        foreach (var name in batch)
                            if (present.Add(name)) DefaultNoteFontFamilyBox.Items.Add(new ComboBoxItem { Content = name });
                    }, DispatcherPriority.Background);
                }
            }
            catch (Exception error)
            {
                // The preferred and saved font choices remain usable if discovery is unavailable.
                Debug.WriteLine($"Settings font discovery: {error.Message}");
                if (_templateFontNamesTask?.IsFaulted == true) _templateFontNamesTask = null;
            }
            finally { _isLoadingTemplateFonts = false; }
        }

        private static List<string> TemplateFontNames()
        {
            if (_templateFontNames is { } cached)
                return cached;

            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fontName in PreferredTemplateFonts)
            {
                if (seen.Add(fontName))
                    names.Add(fontName);
            }

            foreach (var fontFamily in Fonts.SystemFontFamilies
                         .Select(fontFamily => fontFamily.Source)
                         .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(fontFamily) && seen.Add(fontFamily))
                    names.Add(fontFamily);
            }

            _templateFontNames = names;
            return names;
        }

        private static void SelectOrInsertComboContent(ComboBox comboBox, string content)
        {
            foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
            {
                if (!string.Equals(item.Content?.ToString(), content, StringComparison.OrdinalIgnoreCase))
                    continue;
                comboBox.SelectedItem = item;
                return;
            }

            var added = new ComboBoxItem { Content = content };
            comboBox.Items.Insert(0, added);
            comboBox.SelectedItem = added;
        }

        private static void SelectOrInsertComboTag(ComboBox comboBox, double value, string content)
        {
            foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
            {
                if (Math.Abs(TemplateTag(item, double.NaN) - value) >= 0.1)
                    continue;
                comboBox.SelectedItem = item;
                return;
            }

            var added = new ComboBoxItem { Content = content, Tag = value };
            comboBox.Items.Add(added);
            comboBox.SelectedItem = added;
        }

        private static double TemplateTag(ComboBoxItem item, double fallback)
            => item.Tag is double value && !double.IsNaN(value) && !double.IsInfinity(value) ? value : fallback;

        private static string FormatTemplateNumber(double value)
            => Math.Abs(value - Math.Round(value)) < 0.01
                ? Math.Round(value).ToString(CultureInfo.CurrentCulture)
                : value.ToString("0.##", CultureInfo.CurrentCulture);

        private static string FormatTemplateIndent(double indentSize, string? unitSystem)
        {
            if (string.Equals(MeasurementUnitService.Resolve(unitSystem), AppSettings.UnitSystemMetric, StringComparison.Ordinal))
                return $"{FormatTemplateNumber(indentSize / 96.0 * 2.54)} cm";
            return $"{FormatTemplateNumber(indentSize / 96.0)} in";
        }

        // AI tools

        private void EnableAiFeaturesCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isApplyingSettings) return;
            Change(settings => settings.EnableAiFeatures = EnableAiFeaturesCheckBox.IsChecked == true);
            AiFeatureGate.NotifyChanged();
            ShowAiFeatures(animate: true);
        }

        private void ShowAiFeatures(bool animate)
        {
            var enabled = AiFeatureGate.IsEnabled;
            UiMotion.AnimateLayoutReveal(AiToolsDetailPanel, enabled, animate: animate);
            UiMotion.AnimateLayoutReveal(AiContentDiagnosticsRow, enabled, animate: animate);
            ShowUnusedModels();
        }

        private void RepairLettersCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isApplyingSettings) Change(settings => settings.RepairLettersForAi = RepairLettersCheckBox.IsChecked == true);
        }

        private void ListWhereAiRuns()
        {
            AiRunsOnRow.Visibility = AiComputer.Cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AiRunsOnBox.ItemsSource = new[] { new ComboBoxItem { Tag = "", Content = $"{Text("Automatic")} ({AiComputer.Cards.FirstOrDefault()?.Name})" } }
                .Concat(AiComputer.Cards.Select(card => new ComboBoxItem { Tag = card.Name, Content = card.Name }))
                .Append(new ComboBoxItem { Tag = AiComputer.Processor, Content = Text("AiRunsOnProcessor") }).ToList();
            SelectComboBoxItemByTag(AiRunsOnBox, AppSettingsService.Load().AiRunsOn, "");
        }

        private void AiRunsOnBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isApplyingSettings || GetComboItemTag(AiRunsOnBox.SelectedItem) is not { } runsOn) return;
            Change(settings => settings.AiRunsOn = runsOn);
            AiModels.Tell(); // how well each runs there
        }

        /// <summary>Models are large: those nothing uses any more can go.</summary>
        private void ShowUnusedModels()
        {
            var size = AiModelFiles.Unused(AiFeatureGate.IsEnabled).Sum(file => file.Length);
            UnusedModelsRow.Visibility = size > 0 ? Visibility.Visible : Visibility.Collapsed;
            UnusedModelsRow.Note = string.Format(Text("AiModelsUnusedFormat"), $"{size / 1e9:0.0} GB");
        }

        private void DeleteUnusedModels_Click(object sender, RoutedEventArgs e)
        {
            if (!ModernDialog.ConfirmDanger(Window.GetWindow(this), Text("AiToolsRemoveDownloadedModelsTitle"), Text("AiToolsRemoveDownloadedModelsPrompt"), Text("Delete"))) return;
            foreach (var file in AiModelFiles.Unused(AiFeatureGate.IsEnabled))
                try { file.Delete(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            ShowUnusedModels();
        }

        private static void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", ArgumentList = { path }, UseShellExecute = true });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { }
        }

        // Dictionaries

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading || sender is not Button { DataContext: DownloadItem item }) return;
            if (item.IsDownloaded)
            {
                SpellCheckDictionaryService.DeleteDictionary(item.Key);
                item.IsDownloaded = false;
                NoteEditorWindow.RefreshOpenSpellCheckEditors();
                return;
            }
            _isDownloading = true;
            item.Progress = Text("Downloading");
            try
            {
                SpellCheckDictionaryService.Want(item.Key);
                await SpellCheckDictionaryService.DownloadDictionaryAsync(item.Key);
                item.IsDownloaded = true;
                NoteEditorWindow.RefreshOpenSpellCheckEditors();
            }
            catch (Exception error)
            {
                item.Progress = null;
                ModernDialog.ShowError(Window.GetWindow(this), Text("Error"), string.Format(Text("AiToolsDownloadErrorDialogFormat"), item.Name, error.Message));
            }
            finally
            {
                item.Progress = null;
                _isDownloading = false;
            }
        }

        // Workspace

        private void RecentItemsLimitBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isApplyingSettings || RecentItemsLimitBox.SelectedItem is not ComboBoxItem { Tag: int limit }) return;
            Change(settings => settings.RecentItemsLimit = limit);
            (DataContext as MainViewModel)?.RefreshRecentItemsFromSettings();
        }

        private void EnableSpellCheckCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isApplyingSettings) return;
            NoteEditorWindow.SwitchSpellCheck(EnableSpellCheckCheckBox.IsChecked == true);
        }

        private void LoadLanguages()
        {
            _languages.Clear();
            foreach (var language in SpellCheckDictionaryService.GetSupportedLanguages().OrderByDescending(language => SpellCheckDictionaryService.IsDictionaryDownloaded(language.Key)))
                _languages.Add(new DownloadItem
                {
                    Key = language.Key, Name = SpellCheckDictionaryService.GetFullLanguageLabel(language.Key),
                    IsDownloaded = SpellCheckDictionaryService.IsDictionaryDownloaded(language.Key)
                });
        }

        private async void CheckSpellCheckLanguageUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading) return;
            _isDownloading = true;
            SpellCheckUpdatesButton.IsEnabled = false;
            SpellCheckStatusText.Text = Text("SpellCheckCheckingForUpdates");
            try
            {
                var (checkedCount, updatedCount) = await SpellCheckDictionaryService.CheckAndUpdateAllAsync(new Progress<string>(name =>
                {
                    if (_isDownloading) SpellCheckStatusText.Text = string.Format(Text("SpellCheckCheckingLanguageFormat"), name);
                }));
                _isDownloading = false;
                SpellCheckStatusText.Text = updatedCount > 0 ? string.Format(Text("SpellCheckUpdatesAppliedFormat"), updatedCount) : string.Format(Text("SpellCheckNoUpdatesFormat"), checkedCount);
                NoteEditorWindow.RefreshOpenSpellCheckEditors();
            }
            catch (Exception error)
            {
                SpellCheckStatusText.Text = Text("SpellCheckCheckForUpdatesFailed");
                ModernDialog.ShowError(Window.GetWindow(this), Text("Error"), error.Message);
            }
            finally
            {
                _isDownloading = false;
                SpellCheckUpdatesButton.IsEnabled = true;
            }
        }

        private void OpenSpellCheckDictionariesFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(SpellCheckDictionaryService.Folder);

        private void ManageCustomDictionary_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is { } owner) SpellCheckWordsDialog.ManageCustomDictionary(owner);
        }

        // Flashcards

        /// <summary>One choice for every set. What the two ways know about a card can not be turned into
        /// each other, so changing it starts every card over, and asks first.</summary>
        private void FlashcardSchedulingAlgorithmBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isApplyingSettings || !Enum.TryParse<SpacedRepetitionAlgorithm>(GetComboItemTag(FlashcardSchedulingAlgorithmBox.SelectedItem), out var algorithm)) return;
            var current = AppSettingsService.Load().FlashcardSchedulingAlgorithm;
            if (algorithm == current) return;
            if (!ModernDialog.ConfirmDanger(Window.GetWindow(this), Text("FlashcardSchedulingAlgorithmSwitchTitle"),
                    Text("FlashcardSchedulingAlgorithmSwitchConfirmation"), Text("FlashcardSchedulingAlgorithmSwitch")))
            {
                SelectComboBoxItemByTag(FlashcardSchedulingAlgorithmBox, current.ToString(), nameof(SpacedRepetitionAlgorithm.Sm2));
                return;
            }
            if (DataContext is MainViewModel all) FlashcardStatisticsWindow.ClearAllProgress(all);
            Change(settings => settings.FlashcardSchedulingAlgorithm = algorithm);
        }

        private void FlashcardAudioVolumeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (FlashcardAudioVolumeBox.SelectedItem is ComboBoxItem { Tag: int percent }) Change(settings => settings.FlashcardAudioVolumePercent = percent);
        }

        // Activity

        private void ResetActivitySummary_Click(object sender, RoutedEventArgs e)
        {
            var confirmed = ModernDialog.ConfirmWarning(
                Window.GetWindow(this),
                LocalizationService.GetString("ResetActivitySummaryTitle"),
                LocalizationService.GetString("ResetActivitySummaryPrompt"),
                LocalizationService.GetString("ResetActivitySummary"));

            if (!confirmed)
                return;

            ActivityTracker.Reset();

            if (Application.Current?.MainWindow?.DataContext is MainViewModel mainVm)
                mainVm.RefreshActivityStats();

            ModernDialog.ShowInfo(
                Window.GetWindow(this),
                LocalizationService.GetString("Success"),
                LocalizationService.GetString("ResetActivitySummarySuccess"));
        }

        // Data

        private void ShowLastBackup() => BackupRow.Note = string.Format(Text("BackupNoteFormat"),
            AppSettingsService.Load().LastBackupAt is { } at ? LocalizationService.When(at) : Text("BackupNone"));

        private async void SaveBackup_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is not MainWindow main || main.DataContext is not MainViewModel vm) return;
            var picker = new Microsoft.Win32.SaveFileDialog
            { Title = Text("Backup"), Filter = Text("BackupFilter"), FileName = string.Format(Text("BackupFileFormat"), DateTime.Now.ToString("yyyy-MM-dd")) + ".zip" };
            if (picker.ShowDialog(main) != true) return;
            await WithBackup(SaveBackupButton, "BackupSaving", "BackupFailedFormat", async () =>
            {
                if (!main.EditorWorkspace.SaveOpen()) throw new System.IO.IOException(Text("LibrarySaveFailed"));
                await vm.BackUpAsync(picker.FileName);
                Change(settings => settings.LastBackupAt = DateTime.Now);
            });
            ShowLastBackup();
        }

        private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is not MainWindow main || main.DataContext is not MainViewModel vm) return;
            var picker = new Microsoft.Win32.OpenFileDialog { Title = Text("BackupRestore"), Filter = Text("BackupFilter") };
            if (picker.ShowDialog(main) != true) return;
            await WithBackup(RestoreBackupButton, "BackupRestoring", "BackupRestoreFailedFormat", async () =>
            {
                var backup = await Task.Run(() => LibraryBackup.Read(picker.FileName));
                var damage = await vm.UnpackBackupAsync(picker.FileName);
                var approved = false;
                try
                {
                    // The open documents are saved and closed, as when the app closes.
                    if (!ConfirmRestore(main, backup, damage) || !Animations.WindowCloseCascade.TryCloseOwnedWindows(main)) return;
                    await vm.ApproveRestoreAsync();
                    approved = true;
                }
                finally { if (!approved) vm.DropRestore(); }
                (Application.Current as App)?.Restart();
            });
        }

        internal static bool ConfirmRestore(Window owner, BackupInfo backup, BackupDamage damage)
        {
            if (!damage.IsAny)
                return ModernDialog.ConfirmWarning(owner, Text("BackupRestoreTitle"), string.Format(Text("BackupRestorePromptFormat"),
                    LocalizationService.When(backup.Made), backup.Notes, backup.FlashcardSets, backup.Quizzes, backup.MindMaps), Text("Restore"));
            var says = new List<string>();
            if (damage.Lost.Count > 0) says.Add(string.Format(Text("BackupLostFormat"), string.Join(", ", damage.Lost.Select(Text))));
            if (damage.Damaged.Count > 0) says.Add(string.Format(Text("BackupDamagedFormat"), string.Join(", ", damage.Damaged.Select(kind => $"{Text(kind.Key)} ({kind.Value})"))));
            return ModernDialog.ConfirmWarning(owner, Text("BackupDamagedTitle"), string.Join("\n", says) + "\n\n" + Text("BackupRestoreRestPrompt"), Text("BackupRestoreRest"));
        }

        /// <summary>One at a time, the button telling what goes on; what fails is said.</summary>
        private async Task WithBackup(Button button, string working, string failed, Func<Task> work)
        {
            SaveBackupButton.IsEnabled = RestoreBackupButton.IsEnabled = false;
            button.SetCurrentValue(ContentProperty, Text(working));
            try { await work(); }
            catch (NotABackupException error) { ModernDialog.ShowError(Window.GetWindow(this), Text("Error"), Text(error.Newer ? "BackupNewer" : "BackupNotOne")); }
            catch (Exception error)
            {
                CrashLog.Append("Backup", error);
                ModernDialog.ShowError(Window.GetWindow(this), Text("Error"), string.Format(Text(failed), error.Message));
            }
            finally
            {
                button.GetBindingExpression(ContentProperty)?.UpdateTarget();
                SaveBackupButton.IsEnabled = RestoreBackupButton.IsEnabled = true;
            }
        }

        private void Updates_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppUpdateCoordinator.HasPendingNotice)) RefreshUpdateStatus();
        }

        private void RefreshUpdateStatus()
        {
            if (_isCheckingForUpdates) return;
            var waits = Updates?.HasAvailableUpdate == true;
            UpdatesRow.Note = waits ? string.Format(Text("UpdateAvailableVersionFormat"), Updates!.AvailableVersion) : string.Empty;
            ViewUpdateButton.Visibility = waits ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CheckForUpdatesOnStartup_Changed(object sender, RoutedEventArgs e)
        {
            if (_isApplyingSettings) return;
            var enabled = CheckForUpdatesOnStartupCheckBox.IsChecked == true;
            if (Updates is { } updates) updates.SetAutomaticChecksEnabled(enabled);
            else Change(settings => settings.CheckForUpdatesOnStartup = enabled);
        }

        private void ViewAvailableUpdate_Click(object sender, RoutedEventArgs e)
            => (Window.GetWindow(this) as MainWindow)?.ShowAvailableUpdateDetails();

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_isCheckingForUpdates)
                return;

            _isCheckingForUpdates = true;
            CheckUpdatesButton.IsEnabled = false;
            UpdatesRow.Note = LocalizationService.GetString("CheckingForUpdates");

            try
            {
                if (Updates is not { } updates) return;
                var result = await updates.CheckManuallyAsync();
                if (!IsLoaded || Visibility != Visibility.Visible || Window.GetWindow(this)?.IsVisible != true) return;
                var dialog = new UpdateCheckDialog(result)
                {
                    Owner = Window.GetWindow(this)
                };

                dialog.ShowDialog();
            }
            catch (OperationCanceledException) when (Application.Current?.Dispatcher.HasShutdownStarted == true || !IsLoaded)
            {
            }
            catch (Exception ex)
            {
                if (!IsLoaded || Visibility != Visibility.Visible || Window.GetWindow(this)?.IsVisible != true) return;
                var dialog = new UpdateCheckDialog(
                    LocalizationService.GetString("UpdateCheckFailedTitle"),
                    string.Format(LocalizationService.GetString("UpdateCheckFailedMessageFormat"), ex.Message),
                    GitHubUpdateService.ReleasesUrl)
                {
                    Owner = Window.GetWindow(this)
                };

                dialog.ShowDialog();
            }
            finally
            {
                _isCheckingForUpdates = false;
                CheckUpdatesButton.IsEnabled = true;
                RefreshUpdateStatus();
            }
        }

        private void EnableDiagnosticLoggingCheckBox_Changed(object sender, RoutedEventArgs e) => Change(settings => settings.EnableDiagnosticLogging = EnableDiagnosticLoggingCheckBox.IsChecked == true);
        private void EnableAiContentDiagnosticsCheckBox_Changed(object sender, RoutedEventArgs e) => Change(settings => settings.EnableAiContentDiagnostics = EnableAiContentDiagnosticsCheckBox.IsChecked == true);

        private void ResetFactorySettings_Click(object sender, RoutedEventArgs e)
        {
            if (ModernDialog.ConfirmDanger(Window.GetWindow(this), Text("ResetFactorySettingsTitle"), Text("ResetFactorySettingsPrompt"), Text("ResetFactorySettings")))
                PerformFactoryReset();
        }

        private void PerformFactoryReset()
        {
            try
            {
                // Reset all settings to defaults
                // What came and when the last backup was made are no settings.
                var (bell, lastBackup) = (AppSettingsService.Load().Bell, AppSettingsService.Load().LastBackupAt);
                bell.DoNotDisturb = false;
                var defaultSettings = new AppSettings
                {
                    Bell = bell,
                    LastBackupAt = lastBackup
                };

                AppSettingsService.Save(defaultSettings);

                // Apply language change to reflect new settings
                LocalizationService.SetCulture(defaultSettings.Language);

                // Apply theme change
                ThemeManager.SetTheme(defaultSettings.Theme);

                // Reload the settings in this panel to reflect the reset
                HideAnimated();

                // Show confirmation message
                ModernDialog.ShowInfo(
                    Window.GetWindow(this),
                    LocalizationService.GetString("Success"),
                    LocalizationService.GetString("ResetFactorySettingsSuccess"));

                // Restart the application
                (Application.Current as App)?.Restart();
            }
            catch (Exception ex)
            {
                ModernDialog.ShowError(
                    Window.GetWindow(this),
                    LocalizationService.GetString("Error"),
                    string.Format(LocalizationService.GetString("ResetFactorySettingsFailedFormat"), ex.Message));
            }
        }
    }
}
