using Scriblucent.Controls;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.Views;

public partial class SpellCheckWordsDialog : DialogWindow
{
    private readonly HashSet<string> _original, _words;
    private readonly bool _ignored;
    private bool _ready;
    internal IReadOnlyList<string> Words => _words.OrderBy(w => w, StringComparer.CurrentCultureIgnoreCase).ToArray();

    internal SpellCheckWordsDialog(IEnumerable<string> words, bool ignored = false)
    {
        _original = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
        _words = new HashSet<string>(_original, StringComparer.OrdinalIgnoreCase);
        _ignored = ignored;
        InitializeComponent();
        Title = LocalizationService.GetString(ignored ? "SpellCheckIgnoredWords" : "SpellCheckCustomDictionary");
        DialogShell.Note = LocalizationService.GetString(ignored ? "SpellCheckIgnoredWordsDescription" : "SpellCheckCustomWordsDescription");
        AddRow.Visibility = ignored ? Visibility.Collapsed : Visibility.Visible;
        ResetIgnoredButton.Visibility = ignored ? Visibility.Visible : Visibility.Collapsed;
        _ready = true; RefreshWords();
    }

    internal static void ManageCustomDictionary(Window owner)
    {
        var dialog = new SpellCheckWordsDialog(AppSettingsService.Load().SpellCheckCustomWords) { Owner = owner };
        if (dialog.ShowDialog() != true) return;
        var settings = AppSettingsService.Load(); settings.SpellCheckCustomWords = dialog.Words.ToList();
        AppSettingsService.Save(settings); NoteEditorWindow.RefreshOpenSpellCheckEditors();
    }

    protected override void OnOpening() => SearchBox.Focus();

    private void RefreshWords()
    {
        var search = SearchBox.Text.Trim();
        var visible = Words.Where(w => w.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        WordsList.ItemsSource = visible;
        CountText.Text = string.Format(LocalizationService.GetString("SpellCheckWordCount"), visible.Length, _words.Count);
        EmptyText.Text = LocalizationService.GetString(search.Length > 0 ? "SpellCheckNoMatchingWords"
            : _ignored ? "SpellCheckNoIgnoredWords" : "SpellCheckNoCustomWords");
        EmptyText.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResetIgnoredButton.IsEnabled = _words.Count > 0;
        SaveButton.IsEnabled = !_original.SetEquals(_words);
        RemoveButton.IsEnabled = WordsList.SelectedItems.Count > 0;
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) { if (_ready) RefreshWords(); }
    private void NewWord_Changed(object sender, TextChangedEventArgs e)
    { if (!_ready) return; AddButton.IsEnabled = !string.IsNullOrWhiteSpace(NewWordBox.Text); Validation.Hide(); }
    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var word = NewWordBox.Text.Trim();
        if (!SpellCheckService.IsDictionaryWord(word)) { Validation.Show(LocalizationService.GetString("SpellCheckWordInvalid")); return; }
        if (!_words.Add(word)) { Validation.Show(LocalizationService.GetString("SpellCheckWordExists")); return; }
        NewWordBox.Clear(); SearchBox.Clear(); RefreshWords(); WordsList.SelectedItem = word; WordsList.ScrollIntoView(word); NewWordBox.Focus();
    }
    private void NewWord_KeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.Enter) { Add_Click(sender, e); e.Handled = true; } }
    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    { if (_ready) RemoveButton.IsEnabled = WordsList.SelectedItems.Count > 0; }
    private void Remove_Click(object sender, RoutedEventArgs e)
    { foreach (var word in WordsList.SelectedItems.Cast<string>().ToArray()) _words.Remove(word); RefreshWords(); }
    private void ResetIgnored_Click(object sender, RoutedEventArgs e) { _words.Clear(); RefreshWords(); }
    private void Words_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { Remove_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { WordsList.SelectAll(); e.Handled = true; }
    }
    private void Save_Click(object sender, RoutedEventArgs e) { if (SaveButton.IsEnabled) Leave(true); }
}
