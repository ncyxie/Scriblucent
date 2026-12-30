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
/// One import window for note files, Obsidian vaults and Notion exports, with shared progress and results.
/// </summary>
public partial class NoteImportDialog : DialogWindow
{
    private enum Mode { Files, Obsidian, Notion }
    private Mode _mode;
    private bool _vaultsLoaded;
    private string[] _files = [];
    private enum Stage { Choosing, Importing, Done }

    private readonly MainViewModel _viewModel;
    private readonly ObservableCollection<ObsidianVaultInfo> _vaults = [];
    private CancellationTokenSource? _work;
    /// <summary>What was chosen, read and shown in the preview.</summary>
    private ImportSource? _source;
    private string _notionFile = string.Empty;
    private NoteImportResult? _preview, _imported;
    private Stage _stage;

    public NoteImportDialog(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        VaultList.ItemsSource = _vaults;
        _vaults.CollectionChanged += (_, _) => ShowNextStep();
        ShowNextStep();
        Closed += (_, _) => { _work?.Cancel(); if (_stage != Stage.Importing) UseSource(null); };
    }

    private void SetStage(Stage stage)
    {
        _stage = stage;
        ValidationText.Hide();
        ModePanel.IsEnabled = stage == Stage.Choosing;
        ChoosePanel.Visibility = stage == Stage.Choosing && _mode == Mode.Obsidian ? Visibility.Visible : Visibility.Collapsed;
        NotionPanel.Visibility = stage == Stage.Choosing && _mode == Mode.Notion ? Visibility.Visible : Visibility.Collapsed;
        FilesPanel.Visibility = stage == Stage.Choosing && _mode == Mode.Files ? Visibility.Visible : Visibility.Collapsed;
        ProgressTrack.Visibility = stage == Stage.Importing ? Visibility.Visible : Visibility.Collapsed;
        ProgressFill.Width = 0;
        OnlinePanel.Visibility = Visibility.Collapsed;
        if (stage == Stage.Importing) { ReportScroll.Visibility = Visibility.Collapsed; SetDetail(string.Empty); }
        SecondaryButton.Visibility = Visibility.Visible;
        SecondaryButton.IsEnabled = true;
        SecondaryButton.Content = LocalizationService.GetString(stage == Stage.Done ? "NoteImportUndo" : "Cancel");
        ShowNextStep();
    }

    private bool NothingChosen => _mode switch { Mode.Obsidian => _vaults.Count == 0, Mode.Notion => _notionFile.Length == 0, _ => _files.Length == 0 };

    /// <summary>The main button is the next step: choosing what to import, then importing it. A
    /// vault or an export is read first; its preview says when it may be imported.</summary>
    private void ShowNextStep()
    {
        NoVaults.Visibility = _vaults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoNotionFile.Visibility = _notionFile.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NotionFile.Visibility = _notionFile.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NotionFileList.ItemsSource = Rows(_notionFile);
        ChooseFilesButton.Visibility = ChooseFolderButton.Visibility = ChooseNotionButton.Visibility = NothingChosen ? Visibility.Hidden : Visibility.Visible;
        var choose = _stage == Stage.Choosing && NothingChosen;
        PrimaryButton.Content = LocalizationService.GetString(_stage == Stage.Done ? "Close"
            : !choose ? "Import" : _mode switch { Mode.Obsidian => "ObsidianChooseFolder", Mode.Notion => "NotionChooseFile", _ => "ChooseImportFiles" });
        PrimaryButton.IsEnabled = choose || _stage == Stage.Done || _stage == Stage.Choosing && _mode == Mode.Files;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Done) { Leave(true); return; }
        if (_stage != Stage.Choosing) return;
        if (!NothingChosen) _ = _mode == Mode.Files ? ImportFilesAsync() : ImportAsync();
        else if (_mode == Mode.Obsidian) ChooseFolder_Click(sender, e);
        else if (_mode == Mode.Notion) ChooseNotion_Click(sender, e);
        else ChooseFiles_Click(sender, e);
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        switch (_stage)
        {
            case Stage.Importing:
                _work?.Cancel();
                break;
            case Stage.Done when _imported is { } imported:
                if (_viewModel.Notes.TrashImported(imported.BatchId) == 0) return;
                StatusText.Text = LocalizationService.Count("NoteImportUndone", imported.AddedPages);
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
