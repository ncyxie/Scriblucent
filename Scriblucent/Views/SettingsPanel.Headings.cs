using Scriblucent.Models;
using Scriblucent.Services;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scriblucent.Views;

public partial class SettingsPanel
{
    private int _headingLevel = 1;
    private bool _showingHeading;

    private void HeadingEditor_VisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!HeadingEditor.IsVisible) return;
        ShowHeading();
        if (_templateFontNamesTask is { IsCompletedSuccessfully: true } ready) _headingFonts.Add(ready.Result);
    }

    private void ShowHeading()
    {
        _showingHeading = true;
        try
        {
            if (HeadingPreview.Children.Count == 0)
            {
                for (int level = 1; level <= 6; level++)
                {
                    var choice = new RadioButton
                    {
                        Style = (Style)FindResource("TabButtonStyle"), Tag = level, GroupName = "NoteHeadings",
                        Height = double.NaN, MinHeight = 32, Padding = new Thickness(10, 4, 10, 4),
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        // Keep the level number visible even at 300% in a narrow window.
                        Content = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = new TextBlock() }
                    };
                    choice.Checked += (_, _) =>
                    {
                        if (_showingHeading) return;
                        _headingLevel = (int)choice.Tag;
                        ShowHeading();
                    };
                    HeadingPreview.Children.Add(choice);
                }
                HeadingPreview.Children.Add(new TextBlock { Margin = new Thickness(10, 6, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis });
                HeadingFont.Items.Add(Text("HeadingNoteFont"));
                _headingFonts.Add(Controls.FontFamilyChoices.Preferred);
                // Give the virtualizing panel values so it can recycle the visible rows.
                for (int percent = 50; percent <= 300; percent += 5)
                    HeadingSize.Items.Add(percent);
            }

            var settings = AppSettingsService.Load();
            var style = settings.Heading(_headingLevel);
            var noteFont = Text("HeadingNoteFont");
            if ((string)HeadingFont.Items[0] != noteFont) HeadingFont.Items[0] = noteFont;
            if (style.FontFamily is { } family) _headingFonts.Select(family);
            else HeadingFont.SelectedIndex = 0;
            if (!HeadingSize.Items.Contains(style.SizePercent))
                HeadingSize.Items.Insert(HeadingSize.Items.Cast<int>().Count(size => size < style.SizePercent), style.SizePercent);
            HeadingSize.SelectedItem = style.SizePercent;
            HeadingBold.IsChecked = style.Bold;
            HeadingItalic.IsChecked = style.Italic;
            HeadingUnderline.IsChecked = style.Underline;
            HeadingAutoColor.IsEnabled = style.Color is not null;
            HeadingReset.IsEnabled = settings.HeadingStyles.ContainsKey(_headingLevel);
            HeadingsReset.IsEnabled = settings.HeadingStyles.Count > 0;
            ShowHeadingPreview(settings);
        }
        finally { _showingHeading = false; }
    }

    private void ShowHeadingPreview(AppSettings settings)
    {
        var body = (TextBlock)HeadingPreview.Children[6];
        body.Text = Text("HeadingBodySample");
        body.FontFamily = NoteEditorWindow.CreateEditorFontFamily(settings.PreferredFontFamily);
        // Keep the sample readable even for a very small or large new-note template.
        body.FontSize = Math.Clamp(settings.StartingFontSize, 12, 18);
        body.SetResourceReference(ForegroundProperty, "NoteSurfaceForeground");
        foreach (var choice in HeadingPreview.Children.OfType<RadioButton>())
        {
            var level = (int)choice.Tag;
            var style = settings.Heading(level);
            var sample = (TextBlock)((Viewbox)choice.Content).Child;
            sample.Text = Text($"BlockStyleHeading{level}");
            AutomationProperties.SetName(choice, sample.Text);
            sample.FontFamily = style.FontFamily is { } name ? NoteEditorWindow.CreateEditorFontFamily(name) : body.FontFamily;
            sample.FontSize = body.FontSize * style.SizePercent / 100;
            sample.FontWeight = style.Bold ? FontWeights.Bold : FontWeights.Normal;
            sample.FontStyle = style.Italic ? FontStyles.Italic : FontStyles.Normal;
            sample.TextDecorations = style.Underline ? TextDecorations.Underline : null;
            var resource = level == 6 ? "TextColorSecondary" : "NoteSurfaceForeground";
            if (style.Color is { } color) sample.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            else sample.SetResourceReference(ForegroundProperty, resource);
            choice.IsChecked = level == _headingLevel;
            if (level != _headingLevel) continue;
            if (style.Color is null) HeadingColor.SetResourceReference(BackgroundProperty, resource);
            else HeadingColor.Background = sample.Foreground;
        }
    }

    private void SaveHeading(NoteHeadingStyle style)
    {
        AppSettingsService.SetHeadingStyle(_headingLevel, style);
        ShowHeading();
    }

    private void HeadingChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingSettings || _showingHeading || HeadingSize.SelectedItem is not int size) return;
        SaveHeading(AppSettingsService.Load().Heading(_headingLevel) with
        {
            FontFamily = HeadingFont.SelectedIndex > 0 ? HeadingFont.SelectedItem as string : null, SizePercent = size
        });
    }

    private void HeadingFormat_Click(object sender, RoutedEventArgs e) =>
        SaveHeading(AppSettingsService.Load().Heading(_headingLevel) with
        {
            Bold = HeadingBold.IsChecked == true, Italic = HeadingItalic.IsChecked == true, Underline = HeadingUnderline.IsChecked == true
        });

    private void HeadingColor_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ColorPickerDialog { Owner = Window.GetWindow(this), InitialColor = (HeadingColor.Background as SolidColorBrush)?.Color };
        if (dialog.ShowDialog() == true && dialog.SelectedColor is { } color)
            SaveHeading(AppSettingsService.Load().Heading(_headingLevel) with { Color = $"#{color.R:X2}{color.G:X2}{color.B:X2}" });
    }

    private void HeadingAutoColor_Click(object sender, RoutedEventArgs e) =>
        SaveHeading(AppSettingsService.Load().Heading(_headingLevel) with { Color = null });
    private void HeadingReset_Click(object sender, RoutedEventArgs e) => SaveHeading(NoteHeadingStyle.Default(_headingLevel));
    private void HeadingsReset_Click(object sender, RoutedEventArgs e)
    {
        AppSettingsService.ResetHeadingStyles();
        ShowHeading();
    }
}
