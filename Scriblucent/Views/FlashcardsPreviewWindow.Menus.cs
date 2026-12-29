using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent.Views;

/// <summary>The menu at the end of the bar, and the row under it that tells which cards are shown.</summary>
public partial class FlashcardsPreviewWindow
{
    public Action? OpenHistory { get; set; }

    private void MoreMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MoreMenu();
        if (_isStudyMode)
            menu.Switch(AppIconKind.Swap, "StudyAnswersFirst", _studyAnswersFirst, on => { _studyAnswersFirst = on; ShowStudyCard(); })
                .Switch(AppIconKind.Repeat, "FlashcardCramStart", _isCramMode, SwitchCram)
                .Line()
                .Add(AppIconKind.Chart, "FlashcardStatistics", OpenStatistics)
                .Add(AppIconKind.Schedule, "PastStudy", OpenPastStudy);
        else
        {
            var hasCards = _allItems.Any(item => item.SetIndex == _currentSetIndex);
            menu.Add(AppIconKind.Chart, "FlashcardStatistics", OpenStatistics)
                .Add(AppIconKind.Schedule, "PastStudy", OpenPastStudy)
                .Add(AppIconKind.Repeat, "FlashcardCramStart", StartCram, enabled: hasCards && !BulkSelection.IsActive)
                .Line()
                .Add(AppIconKind.Group, "NewCardSet", () => TryCreateSet(out _, selectSet: true))
                .Slide(AppIconKind.Speed, "FlashcardFlipSpeed", 0, FlipSpeedRange, AppSettings.MaxFlashcardFlipDelayMilliseconds - _flipDelayMilliseconds,
                    speed => SetFlipDelay(AppSettings.MaxFlashcardFlipDelayMilliseconds - (int)Math.Round(speed)))
                .Line();
            Bar.AddTo(menu, () => OpenHistory?.Invoke())
                .Line()
                .Add(AppIconKind.Import, "FlashcardImportCards", ImportCards)
                .Add(AppIconKind.Download, "Export", Export, enabled: _allItems.Count > 0)
                .Line()
                .Add(AppIconKind.FullScreen, "FullScreen", ToggleFullscreenMode, note: "F11");
        }
        menu.Open(MoreMenuButton);
    }

    private const int FlipSpeedRange = AppSettings.MaxFlashcardFlipDelayMilliseconds - AppSettings.MinFlashcardFlipDelayMilliseconds;

    private void SetFlipDelay(int milliseconds)
    {
        var delay = AppSettings.NormalizeFlashcardFlipDelayMilliseconds(milliseconds);
        if (delay == _flipDelayMilliseconds) return;
        _flipDelayMilliseconds = delay;
        NotifyEdited();
    }

    private void SwitchCram(bool on)
    {
        ExitStudy();
        if (on) StartCram(); else StartStudy();
    }

    private void UpdateFilterRow()
    {
        var inSet = _allItems.Count(item => item.SetIndex == _currentSetIndex);
        FilterChips.Children.Clear();
        void Chip(string text, Action remove, bool due = false)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = text, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var cross = new AppIcon { Kind = AppIconKind.Close, Width = 10, Height = 10, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(cross);
            var chip = new Button { Content = label };
            chip.SetResourceReference(StyleProperty, "FilterChipButtonStyle");
            if (due)
            {
                chip.SetResourceReference(BackgroundProperty, "AccentWarningSubtle");
                chip.SetResourceReference(ForegroundProperty, "AccentWarningSubtleForeground");
            }
            cross.SetBinding(AppIcon.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = chip });
            chip.ToolTip = string.Format(LocalizationService.GetString("RemoveFilterFormat"), text);
            System.Windows.Automation.AutomationProperties.SetName(chip, (string)chip.ToolTip);
            chip.Click += (_, _) => remove();
            FilterChips.Children.Add(chip);
        }
        if (_dueOnly) Chip(LocalizationService.GetString("FlashcardDueCardsOnly"), () => SetDueOnlyFilter(false), due: true);
        if (_statusFilterMaturity is not null) Chip(((FlashcardStatusFilterOption)StatusFilterComboBox.SelectedItem).DisplayName, () => StatusFilterComboBox.SelectedIndex = 0);
        if (_categoryFilter.Length > 0) Chip(_categoryFilter, () => CategoryFilterComboBox.SelectedIndex = 0);
        if (_starredOnly) Chip(LocalizationService.GetString("FlashcardStarredOnly"), () => { StarredOnlyFilterCheckBox.IsChecked = false; SetStarredOnly(false); });
        if (_searchText.Trim() is { Length: > 0 } search) Chip($"“{search}”", () => FlashcardSearchTextBox.Clear());

        FilterCountText.Text = string.Format(LocalizationService.GetString("FlashcardsShownFormat"), _items.Count, inSet);
        SetSelectorComboBox.Visibility = _setOptions.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var shown = !_isStudyMode && (_setOptions.Count > 1 || FilterChips.Children.Count > 0 && inSet > 0);
        if (shown != _filterRowShown) UiMotion.AnimateLayoutReveal(FilterRow, _filterRowShown = shown, animate: !_isInitializing);
        ShowEdge();
    }

    /// <summary>The bar alone ends in its own line, and a card being studied goes under nothing.</summary>
    private void ShowEdge() => ListEdge.Visibility = !_isStudyMode && (_filterRowShown || Bar.HasLine) ? Visibility.Visible : Visibility.Collapsed;

    private bool _filterRowShown;
}
