using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private readonly record struct EditorTypographyState(string FontFamily, double FontSize, bool HasMixedFontFamily, bool HasMixedFontSize);
    private static Brush ResolveSelectionColorBrush(DependencyProperty property, Color? color)
    {
        if (color is not { } chosen) return Brushes.Transparent;
        return new SolidColorBrush(property == System.Windows.Documents.TextElement.BackgroundProperty
            ? Color.FromArgb(ThemeManager.CurrentTheme == ThemeManager.DarkTheme ? (byte)55 : (byte)110, chosen.R, chosen.G, chosen.B) : chosen);
    }

    // Fonts.SystemFontFamilies enumerates every installed font via OS interop (commonly
    // 150-400+ on a real machine) - too expensive to redo on every NoteEditorWindow
    // construction (i.e. every note opened). The installed font set doesn't change during a
    // session, so compute the deduplicated, sorted name list once per process and reuse it.
    private static List<string>? _cachedFontNames;

    private static bool TryGetFontSize(object? value, out double fontSize)
    {
        switch (value)
        {
            case double size when size > 0:
                fontSize = size;
                return true;
            case int size when size > 0:
                fontSize = size;
                return true;
            case string sizeText when double.TryParse(sizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSize) && parsedSize > 0:
                fontSize = parsedSize;
                return true;
            default:
                fontSize = 0;
                return false;
        }
    }

    private static FontFamily CreateEditorFontFamily(string? primary)
    {
        var name = string.IsNullOrWhiteSpace(primary) ? DefaultEditorFontFamily : primary.Trim();
        if (name.Contains("Segoe UI Symbol", StringComparison.OrdinalIgnoreCase))
            return new FontFamily(name);

        return new FontFamily($"{GetPrimaryFontFamily(name)}, {EditorSymbolFontFallback}");
    }

    private static string GetPrimaryFontFamily(string? fontFamilySource)
    {
        if (string.IsNullOrWhiteSpace(fontFamilySource))
            return DefaultEditorFontFamily;

        var primary = fontFamilySource.Split(',')[0].Trim();
        return string.IsNullOrWhiteSpace(primary) ? DefaultEditorFontFamily : primary;
    }

    private void InitializeEditorFormattingOptions()
    {
        PopulateFontFamilyOptions();
        PopulateFontSizeOptions();
    }

    private static List<string> GetOrBuildFontNames()
    {
        if (_cachedFontNames is { } cached)
            return cached;

        var fontNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFontName(string? fontName)
        {
            if (string.IsNullOrWhiteSpace(fontName))
                return;

            if (!seen.Add(fontName))
                return;

            fontNames.Add(fontName);
        }

        foreach (var fontName in PreferredFontFamilyOptions)
            AddFontName(fontName);

        foreach (var fontFamily in Fonts.SystemFontFamilies
                     .Select(fontFamily => fontFamily.Source)
                     .OrderBy(fontName => fontName, StringComparer.CurrentCultureIgnoreCase))
        {
            AddFontName(fontFamily);
        }

        _cachedFontNames = fontNames;
        return fontNames;
    }

    private void PopulateFontFamilyOptions()
    {
        FontFamilyBox.Items.Clear();
        _fontFamilyItemsByName.Clear();
        foreach (var fontName in PreferredFontFamilyOptions)
        {
            var item = CreateEditorComboBoxItem(fontName);
            FontFamilyBox.Items.Add(item);
            _fontFamilyItemsByName[fontName] = item;
        }
        FontFamilyBox.DropDownOpened += PopulateInstalledFontFamilies;
    }

    private void PopulateInstalledFontFamilies(object? sender, EventArgs e)
    {
        FontFamilyBox.DropDownOpened -= PopulateInstalledFontFamilies;
        var syncing = _isSyncingFontSelectors;
        _isSyncingFontSelectors = true;
        try
        {
            var selected = FontFamilyBox.SelectedItem;
            // Reuse the selected/preferred items; never replace the current selection.
            var items = GetOrBuildFontNames().Select(name =>
                _fontFamilyItemsByName.TryGetValue(name, out var item) ? item : CreateEditorComboBoxItem(name)).ToList();
            foreach (var existing in FontFamilyBox.Items.OfType<ComboBoxItem>())
                if (!items.Contains(existing)) items.Add(existing);
            FontFamilyBox.Items.Clear();
            _fontFamilyItemsByName.Clear();
            foreach (var item in items)
            {
                FontFamilyBox.Items.Add(item);
                _fontFamilyItemsByName[item.Content.ToString()!] = item;
            }
            FontFamilyBox.SelectedItem = selected;
        }
        finally { _isSyncingFontSelectors = syncing; }
    }

    private void PopulateFontSizeOptions()
    {
        FontSizeBox.Items.Clear();
        _fontSizeItemsByContent.Clear();
        foreach (var fontSize in WordFontSizes)
        {
            var content = FormatFontSize(fontSize);
            var item = CreateEditorComboBoxItem(content, fontSize);
            FontSizeBox.Items.Add(item);
            _fontSizeItemsByContent[content] = item;
        }
    }

    private void PopulateIndentSizeOptions()
    {
        IndentSizeBox.Items.Clear();
        foreach (var indentSize in WordIndentSizes)
            IndentSizeBox.Items.Add(CreateEditorComboBoxItem(FormatIndentSizeLabel(indentSize, _measurementUnitSystem), indentSize));
    }

    private ComboBoxItem CreateEditorComboBoxItem(string content, object? tag = null)
    {
        var item = new ComboBoxItem
        {
            Content = content,
            Tag = tag
        };

        if (TryFindResource("EditorFontComboBoxItemStyle") is Style style)
            item.Style = style;

        return item;
    }

    private void FontButton_ToolTipOpening(object sender, ToolTipEventArgs e)
        => UpdateFontButtonText();

    private void FontFamilyBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFontSelectors)
            return;

        if (!TryGetSelectedComboBoxContent(FontFamilyBox, out var fontName))
            return;

        ApplyEditorFontFamily(fontName);
    }

    private void ApplyEditorFontFamily(string fontName)
    {
        ApplyWebFontFamily(fontName);
    }

    private void FontSizeBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFontSelectors)
            return;

        if (!TryGetSelectedComboBoxContent(FontSizeBox, out var sizeText)
            || !double.TryParse(sizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
        {
            return;
        }

        ApplyEditorFontSize(NormalizeEditorFontSize(size));
    }

    private void IncreaseFontSizeButton_Click(object sender, RoutedEventArgs e)
        => BumpEditorFontSize(+1);

    private void DecreaseFontSizeButton_Click(object sender, RoutedEventArgs e)
        => BumpEditorFontSize(-1);

    private void BumpEditorFontSize(int direction)
    {
        var currentSize = NormalizeEditorFontSize(ResolveCurrentSelectionTypography().FontSize);
        var nextSize = ResolveAdjacentFontSize(currentSize, direction);
        if (Math.Abs(nextSize - currentSize) < 0.01)
            return;

        ApplyEditorFontSize(nextSize);
        _isSyncingFontSelectors = true;
        try
        {
            SelectOrAddFontSizeItem(nextSize);
        }
        finally
        {
            _isSyncingFontSelectors = false;
        }
    }

    private static double ResolveAdjacentFontSize(double currentSize, int direction)
    {
        if (direction > 0)
        {
            foreach (var size in WordFontSizes)
            {
                if (size > currentSize + 0.01)
                    return size;
            }

            return WordFontSizes[^1];
        }

        for (var i = WordFontSizes.Length - 1; i >= 0; i--)
        {
            if (WordFontSizes[i] < currentSize - 0.01)
                return WordFontSizes[i];
        }

        return WordFontSizes[0];
    }

    private void ApplyEditorFontSize(double size)
    {
        ApplyWebFontSize(NormalizeEditorFontSize(size));
    }

    private void ClearFormattingButton_Click(object sender, RoutedEventArgs e)
    {
        SendWebEditorCommand(EditorCommand.ClearFormatting);
    }

    private void LineSpacingBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingLineSpacingSelector || LineSpacingBox.SelectedItem is not ComboBoxItem item
            || !double.TryParse(item.Content?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var spacing)) return;
        var multiplier = NormalizeLineSpacingMultiplier(spacing);
        if (WebStateFlag("empty")) _lineSpacingMultiplier = multiplier;
        SendWebEditorCommand(EditorCommand.LineSpacing, new System.Text.Json.Nodes.JsonObject { ["value"] = multiplier });
    }

    private void IndentSizeBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingIndentSizeSelector || IndentSizeBox.SelectedItem is not ComboBoxItem item
            || !double.TryParse(item.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var size)) return;
        var previous = _indentSize;
        _indentSize = NormalizeIndentSize(size);
        PostWebEditorOptions();
        SendWebEditorCommand(EditorCommand.RescaleIndent, new System.Text.Json.Nodes.JsonObject { ["from"] = previous, ["to"] = _indentSize });
        MarkEditorContentChanged();
    }

    private static double NormalizeEditorFontSize(double fontSize)
    {
        if (double.IsNaN(fontSize) || double.IsInfinity(fontSize) || fontSize <= 0)
            return 14;

        return Math.Clamp(fontSize, 1, 300);
    }

    private void SyncLineSpacingSelectorFromPreference()
    {
        _isSyncingLineSpacingSelector = true;

        try
        {
            var spacingText = _lineSpacingMultiplier.ToString("0.##", CultureInfo.InvariantCulture);
            SelectComboBoxItemByContent(LineSpacingBox, spacingText, "1.0", StringComparison.Ordinal);
        }
        finally
        {
            _isSyncingLineSpacingSelector = false;
        }
    }

    private void SyncIndentSizeSelectorFromPreference()
    {
        _isSyncingIndentSizeSelector = true;

        try
        {
            _indentSize = NormalizeIndentSize(_indentSize);
            if (!TrySelectComboBoxItemByTag(IndentSizeBox, _indentSize))
            {
                _indentSize = DefaultIndentSize;
                TrySelectComboBoxItemByTag(IndentSizeBox, DefaultIndentSize);
            }
        }
        finally
        {
            _isSyncingIndentSizeSelector = false;
        }
    }

    private static double NormalizeLineSpacingMultiplier(double spacing)
    {
        if (double.IsNaN(spacing) || double.IsInfinity(spacing))
            return 1.0;

        return Math.Clamp(spacing, 0.8, 3.0);
    }

    private static double NormalizeIndentSize(double indentSize)
    {
        if (double.IsNaN(indentSize) || double.IsInfinity(indentSize))
            return DefaultIndentSize;

        var clamped = Math.Clamp(indentSize, MinimumIndentSize, MaximumIndentSize);
        foreach (var option in WordIndentSizes)
        {
            if (Math.Abs(option - clamped) < 0.1)
                return option;
        }

        return DefaultIndentSize;
    }

    private void ToggleBoldButton_Click(object sender, RoutedEventArgs e)
    {
        SendWebEditorCommand(EditorCommand.Bold);
    }

    private void ToggleItalicButton_Click(object sender, RoutedEventArgs e)
    {
        SendWebEditorCommand(EditorCommand.Italic);
    }

    private void ToggleUnderlineButton_Click(object sender, RoutedEventArgs e)
    {
        SendWebEditorCommand(EditorCommand.Underline);
    }

    private void ToggleStrikethroughButton_Click(object sender, RoutedEventArgs e)
    {
        SendWebEditorCommand(EditorCommand.Strike);
    }

    private void TextColorButton_Click(object sender, RoutedEventArgs e)
        => OpenButtonContextMenu(TextColorButton);

    private void HighlightButton_Click(object sender, RoutedEventArgs e)
        => OpenButtonContextMenu(HighlightButton);

    private void TextColorChooseMenuItem_Click(object sender, RoutedEventArgs e)
        => ChooseAndApplySelectionColor(TextElement.ForegroundProperty);

    private void TextColorClearMenuItem_Click(object sender, RoutedEventArgs e)
        => ApplySelectionColor(TextElement.ForegroundProperty, null);

    private void HighlightChooseMenuItem_Click(object sender, RoutedEventArgs e)
        => ChooseAndApplySelectionColor(TextElement.BackgroundProperty);

    private void HighlightClearMenuItem_Click(object sender, RoutedEventArgs e)
        => ApplySelectionColor(TextElement.BackgroundProperty, null);

    private void ChooseAndApplySelectionColor(DependencyProperty property)
    {
        var dialog = new ColorPickerDialog { Owner = GetDialogOwnerWindow() };
        if (dialog.ShowDialog() == true && dialog.SelectedColor.HasValue)
            ApplySelectionColor(property, dialog.SelectedColor.Value);
    }

    private void ApplySelectionColor(DependencyProperty property, Color? color)
    {
        ApplyWebSelectionColor(property, color);
    }

    private void UpdateFormattingToolbarState()
    {
        if (_webToolbarState is { } state) ApplyWebToolbarState(state);
    }

    private void UpdateFontButtonText()
        => UpdateFontButtonText(ResolveCurrentSelectionTypography());

    private void UpdateFontButtonText(EditorTypographyState typography)
    {
        if (FindName("FontButton") is not Button fontButton)
            return;

        var mixedText = GetMixedSelectionText();
        var fontFamily = typography.HasMixedFontFamily ? mixedText : typography.FontFamily;
        var fontSize = typography.HasMixedFontSize ? mixedText : FormatFontSize(typography.FontSize);
        var tooltip = string.Format(LocalizationService.GetString("FontButtonFormat"), fontFamily, fontSize);
        if (string.Equals(_lastFontButtonTooltip, tooltip, StringComparison.Ordinal))
            return;

        _lastFontButtonTooltip = tooltip;
        fontButton.ToolTip = tooltip;
    }

    private void SyncFontSelectorsFromSelection()
    {
        var typography = ResolveCurrentSelectionTypography();
        _isSyncingFontSelectors = true;

        try
        {
            if (typography.HasMixedFontFamily)
            {
                if (FontFamilyBox.SelectedIndex != -1)
                    FontFamilyBox.SelectedIndex = -1;
            }
            else
            {
                SelectOrAddFontFamilyItem(typography.FontFamily);
            }

            if (typography.HasMixedFontSize)
            {
                if (FontSizeBox.SelectedIndex != -1)
                    FontSizeBox.SelectedIndex = -1;
            }
            else
            {
                SelectOrAddFontSizeItem(typography.FontSize);
            }
        }
        finally
        {
            _isSyncingFontSelectors = false;
        }

        UpdateFontButtonText(typography);
    }

    private EditorTypographyState ResolveCurrentSelectionTypography()
    {
        return WebTypography();
    }

    private bool TryGetSelectedComboBoxContent(ComboBox comboBox, out string content)
    {
        if (comboBox.SelectedItem is ComboBoxItem { Content: not null } item)
        {
            content = item.Content.ToString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(content);
        }

        content = comboBox.SelectedItem?.ToString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(content);
    }

    private void SelectOrAddFontFamilyItem(string fontFamily)
    {
        if (TrySelectFontFamilyItem(fontFamily))
            return;

        var item = CreateEditorComboBoxItem(fontFamily);
        FontFamilyBox.Items.Add(item);
        _fontFamilyItemsByName[fontFamily] = item;
        FontFamilyBox.SelectedItem = item;
    }

    private void SelectOrAddFontSizeItem(double fontSize)
    {
        var content = FormatFontSize(fontSize);
        if (TrySelectFontSizeItem(content))
            return;

        var item = CreateEditorComboBoxItem(content, fontSize);
        FontSizeBox.Items.Add(item);
        _fontSizeItemsByContent[content] = item;
        FontSizeBox.SelectedItem = item;
    }

    private bool TrySelectFontFamilyItem(string fontFamily)
    {
        if (TryGetSelectedComboBoxContent(FontFamilyBox, out var current)
            && string.Equals(current, fontFamily, StringComparison.OrdinalIgnoreCase)
            && FontFamilyBox.SelectedIndex >= 0)
        {
            return true;
        }

        if (!_fontFamilyItemsByName.TryGetValue(fontFamily, out var item))
            return false;

        if (!ReferenceEquals(FontFamilyBox.SelectedItem, item))
            FontFamilyBox.SelectedItem = item;

        return true;
    }

    private bool TrySelectFontSizeItem(string content)
    {
        if (TryGetSelectedComboBoxContent(FontSizeBox, out var current)
            && string.Equals(current, content, StringComparison.Ordinal)
            && FontSizeBox.SelectedIndex >= 0)
        {
            return true;
        }

        if (!_fontSizeItemsByContent.TryGetValue(content, out var item))
            return false;

        if (!ReferenceEquals(FontSizeBox.SelectedItem, item))
            FontSizeBox.SelectedItem = item;

        return true;
    }

    private static void SelectComboBoxItemByContent(ComboBox comboBox, string preferredContent, string fallbackContent, StringComparison comparison)
    {
        if (!TrySelectComboBoxItemByContent(comboBox, preferredContent, comparison)
            && !TrySelectComboBoxItemByContent(comboBox, fallbackContent, comparison)
            && comboBox.Items.Count > 0)
        {
            comboBox.SelectedIndex = 0;
        }
    }

    private static bool TrySelectComboBoxItemByContent(ComboBox comboBox, string content, StringComparison comparison)
    {
        if (TryGetSelectedComboBoxContentStatic(comboBox, out var current)
            && string.Equals(current, content, comparison)
            && comboBox.SelectedIndex >= 0)
        {
            return true;
        }

        foreach (var option in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (!string.Equals(option.Content?.ToString(), content, comparison))
                continue;

            if (!ReferenceEquals(comboBox.SelectedItem, option))
                comboBox.SelectedItem = option;

            return true;
        }

        return false;
    }

    private static bool TryGetSelectedComboBoxContentStatic(ComboBox comboBox, out string content)
    {
        if (comboBox.SelectedItem is ComboBoxItem { Content: not null } item)
        {
            content = item.Content.ToString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(content);
        }

        content = comboBox.SelectedItem?.ToString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(content);
    }

    private static bool TrySelectComboBoxItemByTag(ComboBox comboBox, double tagValue)
    {
        foreach (var option in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (!TryGetFontSize(option.Tag, out var optionValue)
                || Math.Abs(optionValue - tagValue) >= 0.1)
            {
                continue;
            }

            if (!ReferenceEquals(comboBox.SelectedItem, option))
                comboBox.SelectedItem = option;

            return true;
        }

        return false;
    }

    private static string FormatFontSize(double fontSize)
    {
        fontSize = NormalizeEditorFontSize(fontSize);
        return FormatCompactNumber(fontSize);
    }

    private static string FormatIndentSizeLabel(double indentSize, string measurementUnitSystem)
    {
        if (string.Equals(
                AppSettings.NormalizeMeasurementUnitSystem(measurementUnitSystem),
                AppSettings.UnitSystemMetric,
                StringComparison.Ordinal))
        {
            return $"{FormatCompactNumber(indentSize / DipsPerInch * CentimetersPerInch)} cm";
        }

        return $"{FormatCompactNumber(indentSize / DipsPerInch)} in";
    }

    private static string FormatCompactNumber(double value)
        => Math.Abs(value - Math.Round(value)) < 0.01
            ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string GetMixedSelectionText()
    {
        var text = LocalizationService.GetString("MixedSelection");
        return string.Equals(text, "MixedSelection", StringComparison.Ordinal) ? "Mixed" : text;
    }

}
