using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private AudioClipPlayer? _noteAudio;
    private string? _noteAudioSource;
    private (string Command, JsonObject Args)? _pendingPlace;
    private bool _addingAttachment;

    private void InsertMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var item in BuildNoteInsertItems()) menu.Items.Add(item);
        InsertMenuButton.ContextMenu = menu;
        OpenButtonContextMenu(InsertMenuButton);
    }

    /// <summary>Toolbar and document context menus expose the same insertion choices.</summary>
    private IReadOnlyList<Control> BuildNoteInsertItems()
    {
        MenuItem Item(string key, Action action)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) => action(); return item;
        }
        MenuItem Block(string key, string kind, int level = 0) => Item(key,
            () => SendWebEditorCommand(EditorCommand.InsertBlock, new JsonObject { ["kind"] = kind, ["level"] = level }));
        var section = new MenuItem { Header = LocalizationService.GetString("NoteToggleSection") };
        section.Items.Add(Block("SlashText", "toggle"));
        for (var level = 1; level <= 6; level++) section.Items.Add(Block($"BlockStyleHeading{level}", "toggle", level));
        var formulas = new MenuItem { Header = LocalizationService.GetString("SlashFormula") };
        formulas.Items.Add(Block("SlashInlineFormula", "inlineFormula"));
        formulas.Items.Add(Block("SlashFormula", "formula"));
        return [
            Item("NewSubpage", NewSubpage),
            Item("InsertTable", OpenTableSizePicker),
            Item("InsertPicture", () => _ = InsertWebPictureAsync()),
            Item("InsertSketch", () => _ = OpenWebSketchAsync()),
            Item("NoteAttachFile", () => _ = HandleNoteActionAsync(new JsonObject { ["action"] = "insertFile" })),
            new Separator(),
            section, Block("NoteColumns", "columns"), Block("SlashCallout", "callout"),
            Item("SlashNote", () => _ = HandleNoteActionAsync(new JsonObject { ["action"] = "insertNote" })),
            new Separator(),
            Item("InsertLink", () => _ = EditWebLinkAsync(existing: false)), Block("SlashFootnote", "footnote"), formulas,
            Item("InsertDivider", () => SendWebEditorCommand(EditorCommand.InsertDivider))
        ];
    }

    private MenuItem BuildNoteInsertMenu()
    {
        var menu = new MenuItem { Header = LocalizationService.GetString("EditorInsertGroup"), IsEnabled = !_protectedWebContent && !_isWebEditorLoading };
        foreach (var item in BuildNoteInsertItems()) menu.Items.Add(item);
        return menu;
    }

    private bool AddWebAttachmentMenu(ContextMenu menu, JsonObject info)
    {
        if (info["attachment"] is not JsonObject attachment) return false;
        var src = ScribDoc.Text(attachment["src"]) ?? string.Empty;
        var name = ScribDoc.Text(attachment["name"]) ?? string.Empty;
        var mime = ScribDoc.Text(attachment["mime"]) ?? string.Empty;
        void AddItem(string key, string gesture, Action action)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void FileAction(string action) => _ = HandleNoteActionAsync(new JsonObject { ["action"] = action, ["src"] = src, ["name"] = name, ["mime"] = mime });
        if (ScribDoc.Flag(attachment["audio"]) == true)
        {
            AddItem(ScribDoc.Flag(attachment["playing"]) == true ? "NotePause" : "NotePlay", string.Empty, () => FileAction("audioPlay"));
            AddItem("NoteRestart", string.Empty, () => FileAction("audioRestart"));
        }
        else if (ScribDoc.Flag(attachment["previewable"]) == true)
        {
            AddItem("NotePreview", string.Empty, () => FileAction("previewFile"));
        }
        AddItem("NoteSaveCopy", string.Empty, () => FileAction("saveFile"));
        AddItem("NoteOpenExternal", string.Empty, () => FileAction("openFile"));
        menu.Items.Add(new Separator());
        AddItem("Cut", "Ctrl+X", () => _ = CopyFromWebEditorAsync(cut: true));
        AddItem("Copy", "Ctrl+C", () => _ = CopyFromWebEditorAsync(cut: false));
        AddItem("Delete", "Del", () => SendWebEditorCommand(EditorCommand.DeleteSelection));
        return true;
    }

    private bool AddWebEmbedMenu(ContextMenu menu, JsonObject info)
    {
        if (info["embed"] is not JsonObject embed) return false;
        void AddItem(string key, string gesture, Action action)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (ScribDoc.Flag(embed["missing"]) != true && Guid.TryParse(ScribDoc.Text(embed["note"]), out var noteId))
        {
            var part = (JsonObject)embed.DeepClone();
            AddItem("EmbedOpen", string.Empty, () => EmbeddedNotes.Source?.Open(noteId, part));
            menu.Items.Add(new Separator());
        }
        AddItem("Cut", "Ctrl+X", () => _ = CopyFromWebEditorAsync(cut: true));
        AddItem("Copy", "Ctrl+C", () => _ = CopyFromWebEditorAsync(cut: false));
        AddItem("Delete", "Del", () => SendWebEditorCommand(EditorCommand.DeleteSelection));
        return true;
    }

    private async void OnWebFilesDropped(string[] files, int? at)
    {
        var surface = _webEditor; var generation = surface?.DocumentGeneration;
        foreach (var file in files)
        {
            if (!ReferenceEquals(surface, _webEditor) || surface?.DocumentGeneration != generation) break;
            if (Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".svg" or ".svgz")
                await InsertWebPictureAsync(file, at: at);
            else await HandleNoteActionAsync(new JsonObject { ["action"] = "insertFile", ["path"] = file, ["at"] = at });
            at = null;
        }
    }

    internal void NavigateToBlock(Guid id) => Navigate(EditorCommand.GoToBlock, new JsonObject { ["id"] = id.ToString() });
    internal void NavigateToHeading(int nth) => Navigate(EditorCommand.GoToBlock, new JsonObject { ["nth"] = nth });
    internal void NavigateToPlace(JsonObject place) => Navigate(EditorCommand.GoToPlace, new JsonObject { ["place"] = place });

    /// <summary>At once, or as soon as the note is there.</summary>
    private void Navigate(string command, JsonObject args)
    {
        _pendingPlace = (command, args);
        if (!WebEditorDocumentReady) return;
        _webEditor?.Command(command, args);
        _pendingPlace = null;
    }

    private async Task HandleNoteActionAsync(JsonObject message)
    {
        if (ScribDoc.Text(message["action"]) == "openNote") return; // EmbeddedNotes opens it.
        if (ScribDoc.Text(message["action"]) == "newSubpage") { NewSubpage(); return; }
        if (ScribDoc.Text(message["action"]) == "allSubpages") { AllSubpages(); return; }
        if (ScribDoc.Text(message["action"]) == "openSubpage" && Guid.TryParse(ScribDoc.Text(message["pageId"]), out var pageId))
        { if (PageViewModel is { } vm && Application.Current.MainWindow is MainWindow host) host.OpenNoteById(vm,pageId); return; }
        if (_webEditor is not { IsReady: true } surface || _isDisposed) return;
        var generation = surface.DocumentGeneration;
        var action = ScribDoc.Text(message["action"]);
        try
        {
            if (action == "insertFile")
            {
                if (_addingAttachment || _protectedWebContent) return;
                _addingAttachment = true;
                JsonObject? bookmark = null;
                try
                {
                    bookmark = await surface.RequestAsync(HostMessage.PictureInsertion, new JsonObject { ["at"] = message["at"]?.DeepClone() });
                    var source = ScribDoc.Text(message["path"]);
                    if (source is null)
                    {
                        var picker = new OpenFileDialog { Title = LocalizationService.GetString("NoteAttachFile"), Filter = LocalizationService.GetString("NoteAnyFileFilter") };
                        if (picker.ShowDialog(GetDialogOwnerWindow()) != true) return;
                        source = picker.FileName;
                    }
                    var name = Path.GetFileName(source); var id = Guid.NewGuid();
                    var file = await Task.Run(() => NoteMediaStore.PutFile(WebEditorHost.MediaDirectory, id, source));
                    if (_isDisposed || generation != surface.DocumentGeneration) return;
                    surface.RetainMedia(file);
                    surface.Command(EditorCommand.Attachment, new JsonObject { ["mediaId"] = id.ToString(), ["src"] = file, ["name"] = name,
                        ["size"] = new FileInfo(NoteMediaStore.Resolve(WebEditorHost.MediaDirectory, file)!).Length, ["mime"] = ScribDocFiles.Mime(name), ["bookmark"] = bookmark["bookmark"]?.DeepClone() });
                }
                finally { _addingAttachment = false; if (bookmark is not null && !_isDisposed && generation == surface.DocumentGeneration) surface.Command(EditorCommand.CancelInsertion, new JsonObject { ["bookmark"] = bookmark["bookmark"]?.DeepClone() }); }
                return;
            }
            if (action == "insertNote")
            {
                if (_protectedWebContent || EmbeddedNotes.Source is not { } notes) return;
                var place = await surface.RequestAsync(HostMessage.PictureInsertion, new JsonObject());
                var chosen = _isDisposed || generation != surface.DocumentGeneration ? null : notes.Choose(GetDialogOwnerWindow(), _currentDocument?.Id);
                if (_isDisposed || generation != surface.DocumentGeneration) return;
                if (chosen is { } shown && notes.Find(shown) is { } note)
                    surface.Command(EditorCommand.Embed, new JsonObject { ["note"] = shown.ToString(), ["title"] = note.Title, ["bookmark"] = place["bookmark"]?.DeepClone() });
                else surface.Command(EditorCommand.CancelInsertion, new JsonObject { ["bookmark"] = place["bookmark"]?.DeepClone() });
                surface.Focus();
                return;
            }
            if (action == "calloutStyle")
            {
                if (_protectedWebContent) return;
                var attribute = ScribDoc.Text(message["attribute"]); string? value;
                if (attribute == "iconSrc")
                {
                    var picker = new OpenFileDialog { Filter = LocalizationService.GetString("NotePictureFilter") };
                    if (picker.ShowDialog(GetDialogOwnerWindow()) != true) return;
                    var picture = await NotePictures.ReadAsync(await File.ReadAllBytesAsync(picker.FileName));
                    value = await StoreWebPictureAsync(surface, generation, Guid.NewGuid(), picture.Bytes);
                    if (value is null) return;
                }
                else if (attribute is "tint" or "titleColor")
                {
                    var picker = new ColorPickerDialog { Owner = GetDialogOwnerWindow() };
                    if (ScribDoc.Text(message["color"]) is { Length: 7 } hex && hex[0] == '#'
                        && hex.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
                        && System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color initial)
                        picker.InitialColor = initial;
                    if (picker.ShowDialog() != true || picker.SelectedColor is not { } color) return;
                    value = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                }
                else return;
                if (!_isDisposed && generation == surface.DocumentGeneration) surface.Command(EditorCommand.CalloutStyle, new JsonObject { ["pos"] = message["pos"]?.DeepClone(), ["attribute"] = attribute, ["value"] = value });
                return;
            }
            if (action == "audioVolume")
            {
                var settings = AppSettingsService.Load(); settings.FlashcardAudioVolumePercent = (int)Math.Clamp(ScribDoc.Number(message["volume"]) ?? 100, 0, 100);
                if (ScribDoc.Flag(message["persist"]) != false) AppSettingsService.Save(settings);
                if (_noteAudio is not null) _noteAudio.Volume = settings.FlashcardAudioVolumePercent / 100f;
                surface.Command(EditorCommand.AudioState, new JsonObject { ["src"] = _noteAudioSource, ["playing"] = _noteAudio?.IsPlaying == true, ["volume"] = settings.FlashcardAudioVolumePercent });
                return;
            }
            var src = ScribDoc.Text(message["src"]);
            if (src is null) return;
            // Flush before resolving a newly inserted file: the idle snapshot may not be due yet.
            var snapshot = await surface.FlushAsync();
            if (_isDisposed || generation != surface.DocumentGeneration) return;
            var fileRef = ScribDocFiles.Attachments(ScribDoc.Parse(snapshot.Content)).FirstOrDefault(f => f.DataFilePath == src);
            if (fileRef is null) return;
            var path = NoteMediaStore.Resolve(WebEditorHost.MediaDirectory, src);
            if (path is null || !File.Exists(path)) throw new FileNotFoundException(LocalizationService.GetString("NoteAttachmentMissing"));
            switch (action)
            {
                case "audioPlay" or "audioRestart" when fileRef.Mime is "audio/mpeg" or "audio/wav":
                    if (_noteAudio is null)
                    {
                        _noteAudio = new AudioClipPlayer { Volume = AppSettingsService.Load().FlashcardAudioVolumePercent / 100f };
                        _noteAudio.PlaybackStateChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (!_isDisposed) surface.Command(EditorCommand.AudioState, new JsonObject { ["src"] = _noteAudioSource, ["playing"] = _noteAudio?.IsPlaying == true }); });
                        _noteAudio.PlaybackFailed += (_, error) => Dispatcher.BeginInvoke(() => { if (!_isDisposed) ShowStatusIndicator(LocalizationService.GetString("NoteAttachmentCannotPlay")); CrashLog.Append("NoteAudio", error); });
                    }
                    _noteAudioSource = src;
                    if (action == "audioRestart") _noteAudio.Restart(path); else _noteAudio.TogglePlayPause(path);
                    break;
                case "saveFile":
                    var save = new SaveFileDialog { FileName = fileRef.Name, Filter = LocalizationService.GetString("NoteAnyFileFilter") };
                    if (save.ShowDialog(GetDialogOwnerWindow()) == true) await Task.Run(() => File.Copy(path, save.FileName, true));
                    break;
                case "openFile":
                    if (ModernDialog.ConfirmWarning(GetDialogOwnerWindow(), fileRef.Name, LocalizationService.GetString("NoteOpenAttachmentPrompt"), LocalizationService.GetString("Open")))
                        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    break;
                case "previewFile":
                    var dialog = new NoteAttachmentPreview(fileRef, WebEditorOptions()) { Owner = GetDialogOwnerWindow() }; dialog.ShowDialog();
                    break;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!_isDisposed) { CrashLog.Append("NoteAttachment", error); ShowStatusIndicator(LocalizationService.GetString(error is FileNotFoundException ? "NoteAttachmentMissing" : "NoteAttachmentUnavailable")); } }
    }
}
