using System.IO;
using System.Windows;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.Import;

namespace Scriblucent.Views;

public partial class NoteImportDialog
{
    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || FilesPanel is null || _stage != Stage.Choosing) return;
        _work?.Cancel();
        _work = null;
        _vaultMode = VaultMode.IsChecked == true;
        SetStage(Stage.Choosing);
        SummaryPanel.Visibility = ReportScroll.Visibility = Visibility.Collapsed;
        if (_vaultMode)
        {
            if (!_vaultsLoaded)
            {
                _vaultsLoaded = true;
                foreach (var vault in ObsidianVault.Known()) _vaults.Add(vault);
            }
            if (VaultList.SelectedItem is ObsidianVaultInfo selected) _ = PreviewAsync(selected.Path);
            else if (_vaults.Count > 0) VaultList.SelectedIndex = 0;
        }
        else PrimaryButton.IsEnabled = _files.Length > 0;
    }

    private void ChooseFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true,
            Filter = LocalizationService.GetString("SupportedFormats") + "|Scriblucent pages (*.zip)|*.zip", Title = LocalizationService.GetString("SelectFilesToImport") };
        if (picker.ShowDialog(this) != true) return;
        _files = picker.FileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        FilesList.ItemsSource = _files.Select(path => new { Name = Path.GetFileName(path), FullPath = path }).ToArray();
        PrimaryButton.IsEnabled = _files.Length > 0;
        ValidationText.Hide();
    }

    private async Task ImportFilesAsync()
    {
        if (_files.Length == 0) return;
        var work = _work = new CancellationTokenSource();
        SetStage(Stage.Importing);
        SummaryPanel.Visibility = Visibility.Visible;
        var progress = new Progress<double>(value =>
        {
            if (_work != work || _stage != Stage.Importing) return;
            ProgressFill.Width = Math.Max(0, ProgressTrack.ActualWidth * value);
            StatusText.Text = string.Format(LocalizationService.GetString("ObsidianImporting"), (int)Math.Round(value * 100));
        });
        try
        {
            var settings = AppSettingsService.Load();
            var archives = _files.Where(f => Path.GetExtension(f).Equals(".zip", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (archives.Length > 0)
            {
                var read = await Task.Run(() => archives.Select(f => NoteBranchArchive.Read(f, work.Token)).ToList(), work.Token);
                // Each on its own: two archives may hold the same page (exported twice).
                work.Token.ThrowIfCancellationRequested(); foreach (var pages in read) _viewModel.AddPageArchive(pages);
                if (archives.Length == _files.Length) { SetStage(Stage.Done); StatusText.Text = string.Format(LocalizationService.GetString("ImportFilesResult"), read.Sum(pages => pages.Count), 0, 0); return; }
            }
            var result = await Task.Run(() => NoteFileImport.Prepare(_files.Where(f => !archives.Contains(f)).ToArray(), settings, progress, work.Token), work.Token);
            work.Token.ThrowIfCancellationRequested();
            _viewModel.AddImportedNotes(result.Notes);
            SetStage(Stage.Done);
            StatusText.Text = string.Format(LocalizationService.GetString("ImportFilesResult"), result.Notes.Count, result.Skipped, result.Errors.Count);
            var report = new List<string>(result.Errors);
            var missing = result.Notes.Sum(note => NotePackageMedia.Missing(note, _viewModel.NotesMediaPath));
            if (missing > 0) report.Add(string.Format(LocalizationService.GetString("NoteImportMissingPictures"), missing));
            ReportText.Text = string.Join("\n", report);
            ReportScroll.Visibility = report.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SecondaryButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { SetStage(Stage.Choosing); PrimaryButton.IsEnabled = _files.Length > 0; SummaryPanel.Visibility = Visibility.Collapsed; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { SetStage(Stage.Choosing); PrimaryButton.IsEnabled = true; SummaryPanel.Visibility = Visibility.Collapsed; ValidationText.Show(error.Message); }
    }
}
