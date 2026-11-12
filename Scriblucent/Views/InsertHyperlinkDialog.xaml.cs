using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.ViewModels;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Scriblucent.Views;

public partial class InsertHyperlinkDialog : Window
{
    private const string InternalNoteScheme = "scriblucent-note";

    private readonly OverlayDialogAnimator _overlayAnimator;
    private readonly IReadOnlyList<NoteCardViewModel> _noteOptions;
    private int _searchGeneration;

    public string LinkText { get; private set; } = string.Empty;
    public Uri? ResultUri { get; private set; }

    /// <param name="initialUri">An existing link being edited: its web address, or its note.</param>
    public InsertHyperlinkDialog(string initialDisplayText, IReadOnlyList<NoteCardViewModel> noteOptions, Uri? initialUri = null)
    {
        _noteOptions = noteOptions;
        InitializeComponent();
        _overlayAnimator = ((OverlayDialogShell)Content).BindAnimator(this);
        Scriblucent.Services.WindowThemeService.Register(this);
        Loaded += InsertHyperlinkDialog_Loaded;

        NoteResultsListBox.ItemsSource = _noteOptions;
            UpdateSearchState();
        DisplayTextBox.Text = initialDisplayText;
        Closed += (_, _) => _searchGeneration++;

        if (_noteOptions.Count == 0)
            NoteModeRadioButton.IsEnabled = false;

        if (initialUri is not null)
        {
            if (initialUri.Scheme == InternalNoteScheme && string.IsNullOrEmpty(initialUri.Fragment) && Guid.TryParse(initialUri.Host, out var noteId)
                && _noteOptions.FirstOrDefault(option => option.Document.Id == noteId) is { } linkedNote)
            {
                NoteModeRadioButton.IsChecked = true;
                NoteResultsListBox.SelectedItem = linkedNote;
            }
            else
            {
                UrlTextBox.Text = initialUri.OriginalString;
            }
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayDialogBoundsHelper.Apply(this);
    }

    private void InsertHyperlinkDialog_Loaded(object sender, RoutedEventArgs e)
    {
        OverlayDialogBoundsHelper.Apply(this);
        UiMotion.ConfigurePopupsForWindow(this);
        _overlayAnimator.BeginOpen();
        UrlTextBox.Focus();
    }

    private void ModeRadioButton_Checked(object sender, RoutedEventArgs e)
    {
        if (WebModePanel is null || NoteModePanel is null)
            return;

        var isWebMode = ReferenceEquals(sender, WebModeRadioButton);
        WebModePanel.Visibility = isWebMode ? Visibility.Visible : Visibility.Collapsed;
        NoteModePanel.Visibility = isWebMode ? Visibility.Collapsed : Visibility.Visible;
        HideValidationMessage();
    }

    private async void NoteSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (NoteResultsListBox is null)
            return;

        var generation = ++_searchGeneration;
        var query = NoteSearchTextBox.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            NoteResultsListBox.ItemsSource = _noteOptions;
            UpdateSearchState();
            return;
        }

        var matches = new List<NoteCardViewModel>();
        var sliceTimer = Stopwatch.StartNew();
        for (var i = 0; i < _noteOptions.Count; i++)
        {
            if (generation != _searchGeneration)
                return;

            var option = _noteOptions[i];
            if ((option.Title ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase))
                matches.Add(option);

            if (sliceTimer.ElapsedMilliseconds >= 4)
            {
                sliceTimer.Restart();
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }

        if (generation == _searchGeneration)
        {
            NoteResultsListBox.ItemsSource = matches;
            UpdateSearchState();
        }
    }

    private void UpdateSearchState()
    {
        if (NoteNoResults == null) return;
        var empty = NoteResultsListBox.Items.Count == 0;
        NoteNoResults.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        NoteResultsListBox.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NoteResultsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NoteResultsListBox.SelectedItem is not NoteCardViewModel option)
            return;

        if (string.IsNullOrWhiteSpace(DisplayTextBox.Text))
            DisplayTextBox.Text = option.Title;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => BeginCloseAnimation(false);

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        var isWebMode = WebModeRadioButton.IsChecked == true;
        Uri? uri;

        if (isWebMode)
        {
            var rawUrl = UrlTextBox.Text?.Trim() ?? string.Empty;
            if (!TryNormalizeWebUrl(rawUrl, out uri))
            {
                ShowValidationMessage(LocalizationService.GetString("InsertLinkInvalidUrl"));
                return;
            }
        }
        else
        {
            if (NoteResultsListBox.SelectedItem is not NoteCardViewModel option)
            {
                ShowValidationMessage(LocalizationService.GetString("InsertLinkNoNoteSelected"));
                return;
            }

            uri = new Uri($"{InternalNoteScheme}://{option.Document.Id:D}");
        }

        var displayText = DisplayTextBox.Text?.Trim();
        LinkText = string.IsNullOrEmpty(displayText) ? uri!.ToString() : displayText;
        ResultUri = uri;
        BeginCloseAnimation(true);
    }

    private static bool TryNormalizeWebUrl(string rawUrl, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        // Let people type "example.com" without a scheme, same leniency Word's own Insert
        // Hyperlink dialog gives - default to https rather than rejecting it outright.
        var candidate = rawUrl.Contains("://", StringComparison.Ordinal) ? rawUrl : $"https://{rawUrl}";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed))
            return false;

        if (parsed.Scheme == InternalNoteScheme && Guid.TryParse(parsed.Host, out _) && (string.IsNullOrEmpty(parsed.Fragment) || Guid.TryParse(parsed.Fragment.TrimStart('#'), out _)))
        { uri = parsed; return true; }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeMailto)
            return false;

        uri = parsed;
        return true;
    }

    private void ShowValidationMessage(string message)
    {
        ValidationText.Show(message);
    }

    private void HideValidationMessage()
    {
        ValidationText.Hide();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            BeginCloseAnimation(false);
            e.Handled = true;
        }
    }

    private void BeginCloseAnimation(bool accepted)
    {
        _overlayAnimator.BeginClose(() =>
        {
            DialogResult = accepted;
            Close();
        });
    }
}
