using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Localization;
using Scriblucent.Services;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Input;

using Scriblucent.Controls;

namespace Scriblucent.Views
{
    public partial class UpdateCheckDialog : DialogWindow
    {
        private readonly string? _releasesUrl;

        public string CurrentVersionText { get; }
        public string LatestVersionText { get; }
        public string PublishedText { get; }
        public FlowDocument ReleaseNotesDocument { get; }
        public string OpenReleasesText { get; }
        public Visibility PublishedVisibility { get; }
        public Visibility ReleaseNotesVisibility { get; }
        public Visibility OpenReleasesVisibility { get; }

        public UpdateCheckDialog(GitHubUpdateResult result)
        {
            var latest = result.LatestRelease;

            Title = result.IsUpdateAvailable
                ? LocalizationService.GetString("UpdateAvailableTitle")
                : LocalizationService.GetString("AppUpdate");
            CurrentVersionText = result.CurrentVersion;
            LatestVersionText = latest?.TagName ?? LocalizationService.GetString("UpdateNoReleaseVersion");
            PublishedText = latest?.PublishedAt is { } published ? LocalizationService.When(published.LocalDateTime) : string.Empty;
            PublishedVisibility = string.IsNullOrWhiteSpace(PublishedText) ? Visibility.Collapsed : Visibility.Visible;
            ReleaseNotesDocument = ReleaseNotesDocumentBuilder.Build(latest?.Body);
            ReleaseNotesVisibility = ReleaseNotesDocument.Blocks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            OpenReleasesText = result.IsUpdateAvailable
                ? LocalizationService.GetString("OpenRelease")
                : LocalizationService.GetString("OpenReleases");
            OpenReleasesVisibility = Visibility.Visible;
            _releasesUrl = result.IsUpdateAvailable ? latest?.HtmlUrl : result.ReleasesUrl;

            InitializeComponent();
            Card.Note = BuildMessage(result);
            DataContext = this;
        }

        public UpdateCheckDialog(string title, string message, string? releasesUrl = null)
        {
            Title = title;
            CurrentVersionText = AppVersionInfo.DisplayVersion;
            LatestVersionText = LocalizationService.GetString("UpdateLatestVersionUnavailable");
            PublishedText = string.Empty;
            ReleaseNotesDocument = ReleaseNotesDocumentBuilder.Build(null);
            OpenReleasesText = LocalizationService.GetString("OpenReleases");
            PublishedVisibility = Visibility.Collapsed;
            ReleaseNotesVisibility = Visibility.Collapsed;
            OpenReleasesVisibility = string.IsNullOrWhiteSpace(releasesUrl) ? Visibility.Collapsed : Visibility.Visible;
            _releasesUrl = releasesUrl;

            InitializeComponent();
            Card.Note = message;
            DataContext = this;
        }

        private static string BuildMessage(GitHubUpdateResult result)
        {
            if (result.LatestRelease is null)
                return LocalizationService.GetString("UpdateNoReleasesMessage");

            if (!result.HasComparableVersions)
                return LocalizationService.GetString("UpdateVersionCompareUnavailableMessage");

            if (result.IsUpdateAvailable)
            {
                return string.Format(
                    LocalizationService.GetString("UpdateAvailableMessageFormat"),
                    result.LatestRelease.TagName);
            }

            return LocalizationService.GetString("LatestVersion");
        }

        private void ReleaseNotesViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (ReleaseNotesViewer.Template?.FindName("PART_ContentHost", ReleaseNotesViewer) is ScrollViewer scroller)
                SmoothScrollBehavior.HandleMouseWheel(scroller, e);
        }

        private void OpenReleasesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_releasesUrl))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _releasesUrl,
                        UseShellExecute = true
                    });
                }
                catch
                {
                }
            }

            Leave(true);
        }
    }
}
