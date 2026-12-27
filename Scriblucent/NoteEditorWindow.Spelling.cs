using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;
using WeCantSpell.Hunspell;

namespace Scriblucent;

/// <summary>Spell checking of the note, in the language or two it is written in: found by itself, or
/// chosen for this note with the button under the text.</summary>
public partial class NoteEditorWindow
{
    private bool _isSpellCheckEnabled;
    /// <summary>Ignored until the note is closed; "Add to Dictionary" is for good.</summary>
    private readonly HashSet<string> _sessionIgnoredWords = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What this note is to be checked in; null to find it out.</summary>
    private List<string>? _chosenLanguages;
    private IReadOnlyList<string> _spellLanguages = [];
    /// <summary>Held here so that they stay loaded while a note needs them.</summary>
    private IReadOnlyList<WordList> _spellDictionaries = [];
    private string? _missingLanguage;
    private NoteLanguages.Found? _foundLanguages;
    private Task _findingLanguages = Task.CompletedTask;
    private int _findings;

    public void ApplySpellCheckPreference(bool enabled)
    {
        _isSpellCheckEnabled = enabled;
        if (!enabled)
        {
            _findings++; // one under way comes to nothing, and downloads nothing
            (_spellLanguages, _spellDictionaries, _missingLanguage) = ([], [], null);
        }
        RefreshSpellCheckLanguages();
    }

    /// <summary>The dictionaries or the word lists changed: everything is checked again.</summary>
    public void RefreshSpellCheckLanguages()
    {
        _foundLanguages = null;
        ScheduleSpellCheck();
        ShowSpellCheckLanguages();
    }

    internal static void RefreshOpenSpellCheckEditors() => ForOpenEditors(editor => editor.RefreshSpellCheckLanguages(), workspace => workspace.RefreshSpellCheckLanguages());

    internal static void SwitchSpellCheck(bool on)
    {
        var settings = AppSettingsService.Load();
        settings.EnableSpellCheck = on;
        AppSettingsService.Save(settings);
        if (!on) SpellCheckDictionaryService.StopFetching();
        ForOpenEditors(editor => editor.ApplySpellCheckPreference(on), workspace => workspace.ApplySpellCheckPreference(on));
    }

    private static void ForOpenEditors(Action<NoteEditorWindow> alone, Action<EditorWorkspaceWindow> tabs)
    {
        foreach (var window in Application.Current.Windows.OfType<Window>().ToArray())
            if (window is NoteEditorWindow { _isDisposed: false } editor) alone(editor);
            else if (window is EditorWorkspaceWindow workspace) tabs(workspace);
    }

    private void ScheduleSpellCheck()
    {
        if (!_isDisposed) _webEditor?.Post(new JsonObject { ["type"] = HostMessage.SpellReset, ["enabled"] = _isSpellCheckEnabled });
    }

    private void ShowSpellCheckLanguages()
        => SpellCheckLanguageChooserText.Text = !_isSpellCheckEnabled ? LocalizationService.GetString("SpellCheckLanguageChooserOff")
            : _missingLanguage is { } missing
                ? string.Format(LocalizationService.GetString(SpellCheckDictionaryService.IsDownloading(missing) ? "SpellCheckDownloadingFormat" : "SpellCheckNoDictionaryFormat"), SpellCheckDictionaryService.NativeName(missing))
            : _spellLanguages.Count switch
            {
                0 => LocalizationService.GetString("Automatic"),
                1 => SpellCheckDictionaryService.GetFullLanguageLabel(_spellLanguages[0]),
                _ => string.Join(", ", _spellLanguages.Select(SpellCheckDictionaryService.NativeName))
            };

    private void SpellCheckLanguageChooserButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MoreMenu();
        if (_isSpellCheckEnabled)
        {
            menu.Choice(LocalizationService.GetString("Automatic"), _chosenLanguages is null, () => ChooseLanguages(null)).Line();
            var (here, more) = (SpellCheckDictionaryService.Downloaded(), new List<string>());
            foreach (var key in SpellCheckDictionaryService.GetSupportedLanguages().Select(language => language.Key))
                if (here.Contains(key) || _spellLanguages.Contains(key)) Offer(menu, key);
                else more.Add(key);
            if (more.Count > 0) menu.Sub(AppIconKind.None, "SpellCheckMoreLanguages", null, inner => more.ForEach(key => Offer(inner, key)));
        }
        menu.Line()
            .Add(AppIconKind.None, "SpellCheckCustomDictionary", () => SpellCheckWordsDialog.ManageCustomDictionary(GetDialogOwnerWindow()))
            .Add(AppIconKind.None, "SpellCheckIgnoredWords", ManageIgnoredSpellCheckWords, note: _sessionIgnoredWords.Count is > 0 and var count ? count.ToString() : null)
            .Line()
            .Switch(AppIconKind.None, "SpellCheck", _isSpellCheckEnabled, SwitchSpellCheck)
            .Open(SpellCheckLanguageChooserButton);

        // Ticking adds a language to those the note has, and unticking the last leaves it to be found again.
        void Offer(MoreMenu to, string key) => to.Choice(SpellCheckDictionaryService.GetFullLanguageLabel(key), _spellLanguages.Contains(key),
            () => ChooseLanguages(_spellLanguages.Contains(key) ? [.. _spellLanguages.Where(other => other != key)] : [.. _spellLanguages, key]));
    }

    private void ChooseLanguages(List<string>? keys)
    {
        _chosenLanguages = keys is { Count: > 0 } ? keys : null;
        _chosenLanguages?.ForEach(SpellCheckDictionaryService.Want);
        PersistCurrentDocumentEditorUiState();
        RefreshSpellCheckLanguages();
    }

    private void ManageIgnoredSpellCheckWords()
    {
        var dialog = new SpellCheckWordsDialog(_sessionIgnoredWords, ignored: true) { Owner = GetDialogOwnerWindow() };
        if (dialog.ShowDialog() != true) return;
        _sessionIgnoredWords.Clear(); _sessionIgnoredWords.UnionWith(dialog.Words); ScheduleSpellCheck();
    }

    private void IgnoreMisspelledWordForSession(string word)
    {
        _sessionIgnoredWords.Add(word);
        ScheduleSpellCheck();
    }

    private static void AddWordToCustomDictionary(string word)
    {
        var settings = AppSettingsService.Load();
        settings.SpellCheckCustomWords ??= [];
        if (!settings.SpellCheckCustomWords.Contains(word, StringComparer.OrdinalIgnoreCase))
        {
            settings.SpellCheckCustomWords.Add(word);
            AppSettingsService.Save(settings);
        }
        RefreshOpenSpellCheckEditors();
    }

    /// <summary>Checks the paragraphs the page sends, away from the window's thread, and sends the places of
    /// the wrong words back. The first of a round also brings a sample of the whole note, to tell its languages by.</summary>
    private async Task CheckWebSpellingAsync(JsonObject message)
    {
        if (!_isSpellCheckEnabled || _webEditor is not { } surface || message["blocks"] is not JsonArray blocks) return;
        if (ScribDoc.Text(message["sample"]) is { } sample)
        {
            var before = _spellLanguages;
            await (_findingLanguages = FindLanguagesAsync(sample));
            if (_isDisposed) return;
            // Another language than the paragraphs already checked were checked in: all of them again.
            if (message["fresh"]?.GetValue<bool>() != true && !before.SequenceEqual(_spellLanguages)) { ScheduleSpellCheck(); return; }
        }
        else await _findingLanguages;
        var dictionaries = _spellDictionaries;
        var items = blocks.OfType<JsonObject>().Select(block => (Key: ScribDoc.Integer(block["key"]) ?? 0, Text: ScribDoc.Text(block["text"]) ?? string.Empty)).ToList();
        var ignored = new HashSet<string>(AppSettingsService.Load().SpellCheckCustomWords ?? [], StringComparer.OrdinalIgnoreCase);
        ignored.UnionWith(_sessionIgnoredWords);
        var results = await Task.Run(() => items
            .Select(item => (item.Key, Spans: SpellCheckService.FindMisspelledWordSpans(item.Text, dictionaries, ignored)))
            .ToList());
        if (_isDisposed) return;
        surface.Post(new JsonObject
        {
            ["type"] = HostMessage.SpellResults,
            ["generation"] = message["generation"]?.DeepClone(),
            ["results"] = new JsonArray(results.Select(result => (JsonNode)new JsonObject
            {
                ["key"] = result.Key,
                ["spans"] = new JsonArray(result.Spans.SelectMany(span => new JsonNode?[] { span.Start, span.Length }).ToArray())
            }).ToArray())
        });
    }

    private async Task FindLanguagesAsync(string sample)
    {
        var finding = ++_findings;
        var here = SpellCheckDictionaryService.Downloaded();
        var loaded = new Dictionary<string, WordList?>();
        var found = _chosenLanguages is { } chosen ? new(chosen, chosen.FirstOrDefault(key => !here.Contains(key)))
            : await NoteLanguages.FindAsync(sample, here, Load, _foundLanguages);
        var dictionaries = new List<WordList>();
        foreach (var key in found.Keys)
            if (await Load(key) is { } dictionary) dictionaries.Add(dictionary);
        if (finding != _findings) return; // a newer one is under way
        (_foundLanguages, _spellLanguages, _spellDictionaries, _missingLanguage) = (found, found.Keys, dictionaries, found.Missing);
        if (found.Missing is { } missing) _ = FetchAsync(missing);
        if (!_isDisposed) ShowSpellCheckLanguages();

        // Kept until all is found, or one asked twice would be read from the disk twice.
        async Task<WordList?> Load(string key) => loaded.TryGetValue(key, out var held) ? held : loaded[key] = await SpellCheckDictionaryService.GetOrLoadWordListAsync(key);
    }

    private async Task FetchAsync(string language)
    {
        var came = SpellCheckDictionaryService.FetchAsync(language);
        ShowSpellCheckLanguages();
        if (await came) RefreshOpenSpellCheckEditors();
        else if (!_isDisposed) ShowSpellCheckLanguages();
    }
}
