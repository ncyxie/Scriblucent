using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services.Import;
using Scriblucent.ViewModels;

namespace Scriblucent.Views;

/// <summary>
/// Imports an Obsidian vault: pick one of the vaults Obsidian knows (or any folder), see what the
/// import will do, import with progress, then read what changed form, and undo it if wanted.
/// </summary>
public partial class ObsidianImportDialog : Window
{
    private enum Stage { Choosing, Importing, Done }

    private readonly OverlayDialogAnimator _overlayAnimator;
    private readonly MainViewModel _viewModel;
    private readonly ObservableCollection<ObsidianVaultInfo> _vaults = [];
    private CancellationTokenSource? _work;
    private ObsidianVault? _vault;
    private ObsidianImportResult? _imported;
    private Stage _stage;

    public ObsidianImportDialog(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        _overlayAnimator = ((OverlayDialogShell)Content).BindAnimator(this);
        Scriblucent.Services.WindowThemeService.Register(this);
        foreach (var vault in ObsidianVault.Known()) _vaults.Add(vault);
        VaultList.ItemsSource = _vaults;
        _vaults.CollectionChanged += (_, _) => UpdateNoVaults();
        UpdateNoVaults();
        Loaded += Dialog_Loaded;
        Closed += (_, _) => _work?.Cancel();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayDialogBoundsHelper.Apply(this);
    }

    private void Dialog_Loaded(object sender, RoutedEventArgs e)
    {
        OverlayDialogBoundsHelper.Apply(this);
        UiMotion.ConfigurePopupsForWindow(this);
        _overlayAnimator.BeginOpen();
        if (_vaults.Count > 0) VaultList.SelectedIndex = 0;
        else ChooseFolderButton.Focus();
    }

    private void VaultList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_stage == Stage.Choosing && VaultList.SelectedItem is ObsidianVaultInfo vault) _ = PreviewAsync(vault.Path);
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
        if (ReferenceEquals(VaultList.SelectedItem, vault)) _ = PreviewAsync(vault.Path);
        else VaultList.SelectedItem = vault;
    }

    private void UpdateNoVaults() => NoVaults.Visibility = _vaults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void SetDetail(string text)
    {
        DetailText.Text = text;
        DetailText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Copies of the library's notes, for an import to compare against off the UI thread.</summary>
    private List<NoteDocument> Library()
        => _viewModel.AllNoteDocuments().Select(note => new NoteDocument
        {
            Id = note.Id, Title = note.Title, Content = note.Content, ContentFormat = note.ContentFormat,
            ImportOrigin = note.ImportOrigin, IsDeleted = note.IsDeleted
        }).ToList();

    private async Task PreviewAsync(string folder)
    {
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        _vault = null;
        ValidationText.Hide();
        PrimaryButton.IsEnabled = false;
        SummaryPanel.Visibility = Visibility.Visible;
        StatusText.Text = LocalizationService.GetString("ObsidianReading");
        SetDetail(string.Empty);
        ReportScroll.Visibility = Visibility.Collapsed;
        var library = Library();
        var groups = _viewModel.NoteGroupsByName();
        try
        {
            var (vault, preview) = await Task.Run(() =>
            {
                var opened = ObsidianVault.Open(folder, work.Token);
                return (opened, ObsidianImport.Run(opened, library, groups, mediaDirectory: null, cancellation: work.Token));
            }, work.Token);
            if (work != _work) return;
            _vault = vault;
            ShowPreview(vault, preview);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            if (work != _work) return;
            SummaryPanel.Visibility = Visibility.Collapsed;
            ValidationText.Show(string.Format(LocalizationService.GetString("ObsidianFailed"), error.Message));
        }
    }

    private void ShowPreview(ObsidianVault vault, ObsidianImportResult preview)
    {
        var folders = vault.Notes.Select(note => note.Folder).Where(folder => folder.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        StatusText.Text = string.Format(LocalizationService.GetString("ObsidianPreviewCounts"), vault.Notes.Count, folders, preview.Pictures);
        var details = new List<string>();
        if (preview.Updated.Count + preview.Unchanged + preview.KeptEdits.Count + preview.InTrash > 0)
            details.Add(string.Format(LocalizationService.GetString("ObsidianPreviewAgain"), preview.Added.Count, preview.Updated.Count, preview.Unchanged));
        if (preview.KeptEdits.Count > 0) details.Add(string.Format(LocalizationService.GetString("ObsidianPreviewKept"), preview.KeptEdits.Count));
        var work = preview.Added.Count + preview.Updated.Count;
        if (work == 0) details.Add(LocalizationService.GetString("ObsidianPreviewNothing"));
        SetDetail(string.Join("\n", details));
        ShowReport(preview);
        PrimaryButton.IsEnabled = work > 0;
    }

    private void ShowReport(ObsidianImportResult result)
    {
        var report = new StringBuilder();
        if (result.Simplified.Count > 0)
        {
            report.AppendLine(LocalizationService.GetString("ObsidianSimplifiedHeading"));
            foreach (var (kind, notes) in result.Simplified)
                report.Append("•  ").AppendLine(string.Format(LocalizationService.GetString(notes == 1 ? "ObsidianNoteCount" : "ObsidianNoteCountMany"),
                    LocalizationService.GetString("ObsidianSimplified_" + kind), notes));
        }
        void Examples(string key, IReadOnlyCollection<(string Note, string Target)> items)
        {
            if (items.Count == 0) return;
            if (report.Length > 0) report.AppendLine();
            report.AppendLine(string.Format(LocalizationService.GetString(key), items.Count));
            foreach (var (note, target) in items.Take(6)) report.Append("•  ").Append(note).Append(" → ").AppendLine(target);
            if (items.Count > 6) report.AppendLine("…");
        }
        Examples("ObsidianBrokenLinks", result.BrokenLinks);
        Examples("ObsidianMissingFiles", result.MissingFiles);
        ReportText.Text = report.ToString().TrimEnd();
        ReportScroll.Visibility = ReportText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ImportAsync()
    {
        if (_vault is not { } vault) return;
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        SetStage(Stage.Importing);
        var library = Library();
        var groups = _viewModel.NoteGroupsByName();
        var media = _viewModel.NotesMediaPath;
        var progress = new Progress<double>(value =>
        {
            ProgressFill.Width = Math.Max(0, ProgressTrack.ActualWidth * value);
            StatusText.Text = string.Format(LocalizationService.GetString("ObsidianImporting"), (int)Math.Round(value * 100));
        });
        ObsidianImportResult result;
        try { result = await Task.Run(() => ObsidianImport.Run(vault, library, groups, media, progress, work.Token), work.Token); }
        catch (OperationCanceledException)
        {
            SetStage(Stage.Choosing);
            if (VaultList.SelectedItem is ObsidianVaultInfo selected) _ = PreviewAsync(selected.Path);
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStage(Stage.Choosing);
            ValidationText.Show(string.Format(LocalizationService.GetString("ObsidianFailed"), error.Message));
            return;
        }
        var updated = _viewModel.ApplyVaultImport(result);
        _imported = result;
        SetStage(Stage.Done);
        StatusText.Text = updated > 0
            ? string.Format(LocalizationService.GetString("ObsidianDoneUpdated"), result.Added.Count, updated)
            : string.Format(LocalizationService.GetString("ObsidianDone"), result.Added.Count);
        SetDetail(result.KeptEdits.Count > 0 ? string.Format(LocalizationService.GetString("ObsidianPreviewKept"), result.KeptEdits.Count) : string.Empty);
        ShowReport(result);
        SecondaryButton.Visibility = result.Added.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetStage(Stage stage)
    {
        _stage = stage;
        ValidationText.Hide();
        ChoosePanel.Visibility = stage == Stage.Choosing ? Visibility.Visible : Visibility.Collapsed;
        ProgressTrack.Visibility = stage == Stage.Importing ? Visibility.Visible : Visibility.Collapsed;
        ProgressFill.Width = 0;
        if (stage == Stage.Importing) { ReportScroll.Visibility = Visibility.Collapsed; SetDetail(string.Empty); }
        SecondaryButton.Visibility = Visibility.Visible;
        SecondaryButton.IsEnabled = true;
        SecondaryButton.Content = LocalizationService.GetString(stage == Stage.Done ? "ObsidianUndo" : "Cancel");
        PrimaryButton.Content = LocalizationService.GetString(stage == Stage.Done ? "Close" : "Import");
        PrimaryButton.IsEnabled = stage == Stage.Done;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Done) { BeginCloseAnimation(true); return; }
        if (_stage == Stage.Choosing) _ = ImportAsync();
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        switch (_stage)
        {
            case Stage.Importing:
                _work?.Cancel();
                break;
            case Stage.Done when _imported is { } imported:
                var moved = _viewModel.TrashImportedNotes(imported.BatchId);
                if (moved == 0) return;
                StatusText.Text = string.Format(LocalizationService.GetString("ObsidianUndone"), moved);
                SetDetail(string.Empty);
                ReportScroll.Visibility = Visibility.Collapsed;
                SecondaryButton.IsEnabled = false;
                break;
            default:
                BeginCloseAnimation(false);
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _stage != Stage.Importing)
        {
            BeginCloseAnimation(_stage == Stage.Done);
            e.Handled = true;
        }
    }

    private void BeginCloseAnimation(bool accepted)
    {
        _work?.Cancel();
        _overlayAnimator.BeginClose(() =>
        {
            DialogResult = accepted;
            Close();
        });
    }
}
