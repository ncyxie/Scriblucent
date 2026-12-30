using System.IO;
using System.Text;
using System.Windows;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;

namespace Scriblucent.Views;

public partial class NoteImportDialog
{
    private void VaultList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_mode == Mode.Obsidian && _stage == Stage.Choosing && VaultList.SelectedItem is ObsidianVaultInfo) _ = PreviewAsync();
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = LocalizationService.GetString("ObsidianImport") };
        if (picker.ShowDialog(this) != true) return;
        var folder = picker.FolderName;
        if (!ObsidianVault.IsVault(folder)) { ValidationText.Show(LocalizationService.GetString("ObsidianNotAVault")); return; }
        var vault = _vaults.FirstOrDefault(v => string.Equals(Path.GetFullPath(v.Path), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
            ?? new ObsidianVaultInfo(folder, Path.GetFileName(folder.TrimEnd('\\', '/')), null);
        if (!_vaults.Contains(vault)) _vaults.Insert(0, vault);
        if (ReferenceEquals(VaultList.SelectedItem, vault)) _ = PreviewAsync();
        else VaultList.SelectedItem = vault;
    }

    private void ChooseNotion_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Notion (*.zip)|*.zip", Title = LocalizationService.GetString("NotionImport") };
        if (picker.ShowDialog(this) != true) return;
        _notionFile = picker.FileName;
        ShowNextStep();
        _ = PreviewAsync();
    }

    private void UseSource(ImportSource? source)
    {
        _source?.Dispose();
        _source = source;
    }

    private void SetDetail(string text)
    {
        DetailText.Text = text;
        DetailText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Copies of the library's notes, for an import to compare against off the UI thread.</summary>
    private List<NoteDocument> Library()
        => _viewModel.Notes.AllDocuments().Select(note => new NoteDocument
        {
            Id = note.Id, Title = note.Title, Content = note.Content, ContentFormat = note.ContentFormat,
            ParentNoteId = note.ParentNoteId, GroupId = note.GroupId, ImportOrigin = note.ImportOrigin, IsDeleted = note.IsDeleted
        }).ToList();

    /// <summary>Reads what is chosen and shows what importing it would do.</summary>
    private async Task PreviewAsync()
    {
        Func<CancellationToken, ImportSource> open;
        if (_mode == Mode.Notion && _notionFile is { Length: > 0 } file) open = token => NotionExport.Open(file, token);
        else if (_mode == Mode.Obsidian && VaultList.SelectedItem is ObsidianVaultInfo { Path: var folder }) open = token => ObsidianVault.Open(folder, token);
        else return;
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        UseSource(null);
        ValidationText.Hide();
        PrimaryButton.IsEnabled = false;
        SummaryPanel.Visibility = Visibility.Visible;
        StatusText.Text = LocalizationService.GetString("NoteImportReading");
        SetDetail(string.Empty);
        ReportScroll.Visibility = OnlinePanel.Visibility = Visibility.Collapsed;
        var library = Library();
        var groups = _viewModel.Notes.GroupsByName();
        ImportSource? read = null;
        try
        {
            var preview = await Task.Run(() => NoteImport.Run(read = open(work.Token), library, groups, mediaDirectory: null, cancellation: work.Token), work.Token);
            if (work != _work || work.IsCancellationRequested) return;
            UseSource(read);
            read = null;
            ShowPreview(_source!, preview);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            if (work != _work) return;
            SummaryPanel.Visibility = Visibility.Collapsed;
            // What is wrong with a file of its own is already said in the app's words.
            ValidationText.Show(error is InvalidDataException ? error.Message : string.Format(LocalizationService.GetString("NoteImportFailed"), error.Message));
        }
        finally { read?.Dispose(); }
    }

    /// <summary>"8 notes · 2 folders": what there is, without what there is not.</summary>
    private static string Counts(params (string Format, int Count)[] counts)
        => string.Join(" · ", counts.Where((one, index) => index == 0 || one.Count > 0).Select(one => LocalizationService.Count(one.Format, one.Count)));

    private static string Media(ImportMedia media)
    {
        var text = Counts(("PictureCountFormat", media.Pictures), ("FileCountFormat", media.Files));
        if (media.Pictures == 0) text = media.Files > 0 ? LocalizationService.Count("FileCountFormat", media.Files) : string.Empty;
        if (media.FileBytes >= 1024 * 1024) text += $" ({media.FileBytes / 1048576d:N0} MB)";
        return text.Length > 0 ? " · " + text : text;
    }

    /// <summary>"8 notes added · 1 skipped".</summary>
    private static string Result(int added, params (string Format, int Count)[] others)
        => LocalizationService.Count("NoteImportDone", added) + string.Concat(others.Where(one => one.Count > 0).Select(one => " · " + string.Format(LocalizationService.GetString(one.Format), one.Count)));

    private void ShowPreview(ImportSource source, NoteImportResult preview)
    {
        var details = new List<string>();
        if (source is NotionExport export)
        {
            StatusText.Text = Counts(("SubpageCountFormat", export.Pages.Count), ("DatabaseCountFormat", export.Databases)) + Media(preview.Media);
            if (export.RowsOnly > 0) details.Add(LocalizationService.Count("NotionRowsOnly", export.RowsOnly));
        }
        else if (source is ObsidianVault vault)
        {
            var folders = vault.Notes.Select(note => note.Folder).Where(folder => folder.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            StatusText.Text = Counts(("NoteCountFormat", vault.Notes.Count), ("FolderCountFormat", folders)) + Media(preview.Media);
        }
        var work = preview.Added.Count + preview.Updated.Count;
        if (preview.Updated.Count + preview.Unchanged + preview.KeptEdits.Count + preview.InTrash > 0)
            details.Add(work == 0 ? LocalizationService.GetString("NoteImportPreviewNothing")
                : string.Format(LocalizationService.GetString("NoteImportPreviewAgain"), preview.AddedPages, preview.Updated.Count));
        if (preview.KeptEdits.Count > 0) details.Add(LocalizationService.Count("NoteImportPreviewKept", preview.KeptEdits.Count));
        SetDetail(string.Join("\n", details));
        _preview = preview;
        SaveOnline.Content = LocalizationService.Count("NoteImportOnline", preview.Media.Online.Count);
        OnlinePanel.Visibility = preview.Media.Online.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowReport(preview);
        PrimaryButton.IsEnabled = work > 0;
    }

    private void SaveOnline_Changed(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Choosing && _preview is { } preview) ShowReport(preview);
    }

    private void ShowReport(NoteImportResult result)
    {
        var report = new StringBuilder();
        // Online pictures about to be saved are not links.
        var simplified = result.Simplified.Where(one => one.Key != Simplification.RemotePicture || _stage != Stage.Choosing || SaveOnline.IsChecked != true).ToList();
        if (simplified.Count > 0)
        {
            report.AppendLine(LocalizationService.GetString("NoteImportSimplifiedHeading"));
            foreach (var (kind, notes) in simplified)
                report.Append("•  ").Append(LocalizationService.GetString("NoteImportSimplified_" + kind)).Append(" · ").AppendLine(LocalizationService.Count("NoteCountFormat", notes));
        }
        void Examples(string key, IReadOnlyCollection<(string Note, string Target)> items)
        {
            if (items.Count == 0) return;
            if (report.Length > 0) report.AppendLine();
            report.AppendLine(LocalizationService.Count(key, items.Count));
            foreach (var (note, target) in items.Take(6)) report.Append("•  ").Append(note).Append(" → ").AppendLine(target);
            if (items.Count > 6) report.AppendLine("…");
        }
        Examples("NoteImportUnread", result.Failed);
        Examples("NoteImportBrokenLinks", result.BrokenLinks);
        Examples("NoteImportMissingFiles", result.MissingFiles);
        ReportText.Text = report.ToString().TrimEnd();
        ReportScroll.Visibility = ReportText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>An import stopped: the choice again, or nothing more when the window is gone.</summary>
    private void BackToPreview()
    {
        SetStage(Stage.Choosing);
        if (IsVisible) _ = PreviewAsync(); else UseSource(null);
    }

    private async Task ImportAsync()
    {
        if (_source is not { } source) return;
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        var online = SaveOnline.IsVisible && SaveOnline.IsChecked == true ? _preview!.Media.Online : null;
        SetStage(Stage.Importing);
        var library = Library();
        var groups = _viewModel.Notes.GroupsByName();
        var media = _viewModel.Notes.MediaPath;
        var progress = new Progress<double>(value =>
        {
            if (_work != work || _stage != Stage.Importing) return;
            ProgressFill.Width = Math.Max(0, ProgressTrack.ActualWidth * value);
            StatusText.Text = string.Format(LocalizationService.GetString("NoteImporting"), (int)Math.Round(value * 100));
        });
        NoteImportResult result;
        try
        {
            IReadOnlyDictionary<string, byte[]>? pictures = null;
            if (online is not null)
            {
                var done = new Progress<int>(count =>
                {
                    if (_work != work || _stage != Stage.Importing || pictures is not null) return;
                    ProgressFill.Width = ProgressTrack.ActualWidth * count / online.Count;
                    StatusText.Text = string.Format(LocalizationService.GetString("NoteImportDownloading"), count, online.Count);
                });
                ((IProgress<int>)done).Report(0);
                pictures = await Task.Run(() => OnlinePictures.DownloadAsync(online, TimeSpan.FromSeconds(40), Timeout.InfiniteTimeSpan, done, work.Token), work.Token);
            }
            result = await Task.Run(() => NoteImport.Run(source, library, groups, media, progress, work.Token, pictures), work.Token);
        }
        catch (OperationCanceledException)
        {
            BackToPreview();
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStage(Stage.Choosing);
            ValidationText.Show(string.Format(LocalizationService.GetString("NoteImportFailed"), error.Message));
            PrimaryButton.IsEnabled = true;
            if (!IsVisible) UseSource(null);
            return;
        }
        if (work.IsCancellationRequested)
        {
            result.Media.Discard();
            BackToPreview();
            return;
        }
        var updated = _viewModel.Notes.ApplyImport(result);
        UseSource(null);
        _imported = result;
        SetStage(Stage.Done);
        StatusText.Text = Result(result.AddedPages, ("NoteImportUpdated", updated));
        SetDetail(result.KeptEdits.Count > 0 ? LocalizationService.Count("NoteImportPreviewKept", result.KeptEdits.Count) : string.Empty);
        ShowReport(result);
        SecondaryButton.Visibility = result.Added.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
