using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using System.ComponentModel;
using System.Globalization;
using Scriblucent.Services.WebEditor;
using System.Windows;
using System.Windows.Controls;

namespace Scriblucent.Views;

public partial class EditHistoryWindow : Window
{
    public NoteEditHistoryEntry? SelectedVersion { get; private set; }

    public EditHistoryWindow(IEnumerable<NoteEditHistoryEntry> versions)
    {
        InitializeComponent();
        Scriblucent.Services.WindowThemeService.Register(this);

        var source = versions.ToArray();
        if (source.Length < 10_000)
        {
            BindVersions(BuildItems(source));
        }
        else
        {
            HistoryState.IsLoading = true;
            HistoryState.Title = LocalizationService.GetString("MotionStateLoading");
            HistoryState.Description = "";
            var loadStarted = false;
            Loaded += async (_, _) =>
            {
                if (loadStarted)
                    return;

                loadStarted = true;
                var items = await Task.Run(() => BuildItems(source));
                if (IsVisible)
                    BindVersions(items);
            };
        }

        WindowContentEnterHelper.AnimateOnLoaded(this);
    }

    private static List<EditHistoryListItem> BuildItems(NoteEditHistoryEntry[] versions)
        => versions.OrderByDescending(v => v.Timestamp)
            .Select(v => new EditHistoryListItem(v))
            .ToList();

    private void BindVersions(List<EditHistoryListItem> items)
    {
        var completingLoad = HistoryState.IsLoading;
        HistoryState.IsLoading = false;
        HistoryState.Title = LocalizationService.GetString("MotionStateEditTitle");
        HistoryState.Description = LocalizationService.GetString("MotionStateEditDescription");
        HistoryState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryListBox.ItemsSource = items;
        if (completingLoad && HistoryListBox.IsLoaded)
        { HistoryListBox.Opacity = MotionPolicy.Spatial ? .7 : 1; SurfaceMotion.Animate(HistoryListBox, 1, 120, UiMotion.OutSine, false); }
        if (items.Count > 0)
            HistoryListBox.SelectedIndex = 0;
    }

    private void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryListBox.SelectedItem is not EditHistoryListItem item)
            return;

        SelectedVersion = item.Version;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void HistoryListBox_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        RestoreButton_Click(sender, e);
    }

    private sealed class EditHistoryListItem : INotifyPropertyChanged
    {
        private const int PreviewMaxLength = 180;

        private string? _previewText;

        public EditHistoryListItem(NoteEditHistoryEntry version)
        {
            Version = version;
            TimestampText = version.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
        }

        public NoteEditHistoryEntry Version { get; }
        public string TimestampText { get; }

        public event PropertyChangedEventHandler? PropertyChanged;

        // Read only for rows on the screen (the list is virtualized), and away from it: a version is
        // a file of its own, and can be a very long note.
        public string PreviewText
        {
            get
            {
                if (_previewText is null) LoadPreview();
                return _previewText ??= string.Empty;
            }
        }

        private async void LoadPreview()
        {
            var modern = Version.Format == ScribDoc.Format;
            var (content, text) = await Task.Run(() =>
            {
                var content = Version.Content;
                return (content, content is null || !modern ? null
                    : content.Length > ScribDoc.LongLength && ScribDoc.Start(content) is { } start ? ScribDocText.Plain(start) : NoteContentReader.Plain(content, Version.Format));
            });
            // The formats of the old editor are read with its document, on the screen's thread.
            if (content is not null && !modern) text = NoteContentReader.Plain(content, Version.Format);
            _previewText = BuildPreview(text);
            PropertyChanged?.Invoke(this, new(nameof(PreviewText)));
        }

        private static string BuildPreview(string? rawText)
        {
            if (rawText is null)
                return LocalizationService.GetString("EditHistoryUnreadablePreview");
            rawText = rawText.Replace(ScribDocText.ImageSlot.ToString(), " ");

            var normalized = rawText.Replace("\r", " ").Replace("\n", " ").Trim();
            if (string.IsNullOrWhiteSpace(normalized))
                return LocalizationService.GetString("EditHistoryEmptyPreview");

            if (normalized.Contains("[[ScriblucentImage:", StringComparison.Ordinal))
            {
                normalized = System.Text.RegularExpressions.Regex.Replace(
                    normalized,
                    @"\[\[ScriblucentImage:[^\]]+\]\]",
                    string.Empty).Trim();
            }

            if (string.IsNullOrWhiteSpace(normalized))
                return LocalizationService.GetString("EditHistoryEmptyPreview");

            return normalized.Length > PreviewMaxLength
                ? normalized[..PreviewMaxLength] + "..."
                : normalized;
        }
    }
}
