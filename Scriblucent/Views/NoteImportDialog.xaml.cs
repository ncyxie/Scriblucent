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
public partial class NoteImportDialog : Window
{
    private bool _vaultMode;
    private bool _vaultsLoaded;
    private string[] _files = [];
    private enum Stage { Choosing, Importing, Done }

    private readonly OverlayDialogAnimator _overlayAnimator;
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
        _overlayAnimator = ((OverlayDialogShell)Content).BindAnimator(this);
        Scriblucent.Services.WindowThemeService.Register(this);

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
        _overlayAnimator.BeginOpen(() => ChooseFilesButton.Focus());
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
        PrimaryButton.Content = LocalizationService.GetString(stage == Stage.Done ? "Close" : "Import");
        PrimaryButton.IsEnabled = stage == Stage.Done;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Done) { BeginCloseAnimation(true); return; }
        if (_stage == Stage.Choosing) { if (_vaultMode) _ = ImportAsync(); else _ = ImportFilesAsync(); }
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
