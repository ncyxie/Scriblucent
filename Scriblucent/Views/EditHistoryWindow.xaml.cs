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
    private readonly Func<DocumentVersion, Task<string?>> _describe;
    private readonly DocumentVersion? _opened;
    public DocumentVersion? SelectedVersion { get; private set; }

    /// <summary>Lets the person choose a version to bring back; null when they do not.</summary>
    /// <param name="describe">What is in a version, in a line; null when it cannot be read.</param>
    /// <param name="openedAt">When the document was opened: the state it was in then is marked.</param>
    internal static DocumentVersion? Choose(Window? owner, IReadOnlyList<DocumentVersion> versions, Func<DocumentVersion, Task<string?>> describe, DateTime? openedAt)
    {
        if (versions.Count == 0)
        {
            ModernDialog.ShowInfo(owner, LocalizationService.GetString("EditHistoryTitle"), LocalizationService.GetString("NoEditHistory"));
            return null;
        }
        var window = new EditHistoryWindow(versions, describe, openedAt) { Owner = owner };
        return window.ShowDialog() == true ? window.SelectedVersion : null;
    }

    internal EditHistoryWindow(IReadOnlyList<DocumentVersion> versions, Func<DocumentVersion, Task<string?>> describe, DateTime? openedAt = null)
    {
        _describe = describe;
        _opened = DocumentHistory.OpenedIndex(versions, openedAt) is >= 0 and var index ? versions[index] : null;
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

    }

    private List<EditHistoryListItem> BuildItems(DocumentVersion[] versions)
        => versions.OrderByDescending(v => v.Timestamp)
            .Select(v => new EditHistoryListItem(v, _describe, ReferenceEquals(v, _opened)))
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

        private readonly Func<DocumentVersion, Task<string?>> _describe;

        public EditHistoryListItem(DocumentVersion version, Func<DocumentVersion, Task<string?>> describe, bool opened)
        {
            Version = version;
            _describe = describe;
            TimestampText = version.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
            Remark = string.Join("  ·  ", new[] { opened ? LocalizationService.GetString("EditHistoryOpened") : null, version.Title }.Where(text => !string.IsNullOrWhiteSpace(text)));
        }

        public DocumentVersion Version { get; }
        public string TimestampText { get; }
        /// <summary>The title it had, and that it is what was opened.</summary>
        public string Remark { get; }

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
            _previewText = BuildPreview(await _describe(Version));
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
