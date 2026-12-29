using System.Collections.ObjectModel;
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
/// One import window for note files and Obsidian vaults, with shared progress and results.
/// </summary>
public partial class NoteImportDialog : DialogWindow
{
    private bool _vaultMode;
    private bool _vaultsLoaded;
    private string[] _files = [];
    private enum Stage { Choosing, Importing, Done }

    private readonly MainViewModel _viewModel;
    private readonly ObservableCollection<ObsidianVaultInfo> _vaults = [];
    private CancellationTokenSource? _work;
    private ObsidianVault? _vault;
    private ObsidianImportResult? _imported;
    private Stage _stage;

    public NoteImportDialog(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        VaultList.ItemsSource = _vaults;
        _vaults.CollectionChanged += (_, _) => ShowNextStep();
        ShowNextStep();
        Closed += (_, _) => _work?.Cancel();
    }

    private void SetStage(Stage stage)
    {
        _stage = stage;
        ValidationText.Hide();
        ModePanel.IsEnabled = stage == Stage.Choosing;
        ChoosePanel.Visibility = stage == Stage.Choosing && _vaultMode ? Visibility.Visible : Visibility.Collapsed;
        FilesPanel.Visibility = stage == Stage.Choosing && !_vaultMode ? Visibility.Visible : Visibility.Collapsed;
        ProgressTrack.Visibility = stage == Stage.Importing ? Visibility.Visible : Visibility.Collapsed;
        ProgressFill.Width = 0;
        if (stage == Stage.Importing) { ReportScroll.Visibility = Visibility.Collapsed; SetDetail(string.Empty); }
        SecondaryButton.Visibility = Visibility.Visible;
        SecondaryButton.IsEnabled = true;
        SecondaryButton.Content = LocalizationService.GetString(stage == Stage.Done ? "ObsidianUndo" : "Cancel");
        ShowNextStep();
    }

    private bool NothingChosen => _vaultMode ? _vaults.Count == 0 : _files.Length == 0;

    /// <summary>The main button is the next step: choosing what to import, then importing it. A
    /// vault is read first; its preview says when it may be imported.</summary>
    private void ShowNextStep()
    {
        NoVaults.Visibility = _vaults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChooseFilesButton.Visibility = ChooseFolderButton.Visibility = NothingChosen ? Visibility.Hidden : Visibility.Visible;
        var choose = _stage == Stage.Choosing && NothingChosen;
        PrimaryButton.Content = LocalizationService.GetString(_stage == Stage.Done ? "Close"
            : !choose ? "Import" : _vaultMode ? "ObsidianChooseFolder" : "ChooseImportFiles");
        PrimaryButton.IsEnabled = choose || _stage == Stage.Done || _stage == Stage.Choosing && !_vaultMode;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Done) { Leave(true); return; }
        if (_stage != Stage.Choosing) return;
        if (_vaultMode) { if (NothingChosen) ChooseFolder_Click(sender, e); else _ = ImportAsync(); }
        else if (NothingChosen) ChooseFiles_Click(sender, e);
        else _ = ImportFilesAsync();
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        switch (_stage)
        {
            case Stage.Importing:
                _work?.Cancel();
                break;
            case Stage.Done when _imported is { } imported:
                var moved = _viewModel.Notes.TrashImported(imported.BatchId);
                if (moved == 0) return;
                StatusText.Text = string.Format(LocalizationService.GetString("ObsidianUndone"), moved);
                SetDetail(string.Empty);
                ReportScroll.Visibility = Visibility.Collapsed;
                SecondaryButton.IsEnabled = false;
                break;
            default:
                Leave(false);
                break;
        }
    }

    protected override void OnOpened() => GiveKeyboard(PrimaryButton);

    /// <summary>Escape does not stop an import; its own Cancel does.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _stage == Stage.Importing) e.Handled = true;
        base.OnKeyDown(e);
    }

    protected override bool MayLeave(bool accepted) { _work?.Cancel(); return true; }
}
