using Microsoft.Win32;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scriblucent.Behaviors;
using Scriblucent.Controls;

namespace Scriblucent
{
    public partial class NoteEditorWindow : Window, Scriblucent.Services.IHostedDocumentEditor
    {
        private NoteDocument? _currentDocument;
        private bool _isInsertingPicture;

        private bool _isDisposed;
        private bool _isSyncingFontSelectors;
        private bool _isLoadingDocument;
        private bool _isFontPanelOpen;
        private readonly Dictionary<string, ComboBoxItem> _fontFamilyItemsByName =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ComboBoxItem> _fontSizeItemsByContent =
            new(StringComparer.Ordinal);
        private ComboBoxItem? _transientFontSizeItem;
        private string? _lastFontButtonTooltip;
        private double _lineSpacingMultiplier = 1.0;
        private double _indentSize = DefaultIndentSize;
        private string _measurementUnitSystem = AppSettings.UnitSystemImperial;
        private const string DefaultEditorFontFamily = "Calibri";
        // Symbol (not Emoji): WPF renders these as classic monochrome glyphs, which stay
        // sharp and match the UI chrome better than color emoji bitmaps.
        private const string EditorSymbolFontFallback = "Segoe UI Symbol";
        private long _editorChangeVersion;
        private const double DefaultIndentSize = 48.0;
        private const double MinimumIndentSize = 24.0;
        private const double MaximumIndentSize = 144.0;
        private const double DipsPerInch = 96.0;
        private const double CentimetersPerInch = 2.54;
        private const int MaximumInsertedIndentSpaces = 96;
        private const double StatusIndicatorExpandedHeight = 24;
        private static readonly double[] WordFontSizes = [8, 9, 10, 11, 12, 14, 15, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];
        private static readonly double[] WordIndentSizes = [24, 48, 72, 96, 120, 144];
        private static readonly string[] PreferredFontFamilyOptions =
        [
            "Calibri",
            "Aptos",
            "Segoe UI",
            "Arial",
            "Times New Roman",
            "Verdana",
            "Tahoma",
            "Georgia",
            "Trebuchet MS",
            "Cambria",
            "Garamond",
            "Consolas",
            "Courier New"
        ];

        public NoteEditorWindow()
        {
            OpeningStage?.Invoke("native constructor");
            InitializeComponent();
            Bar.RegisterNames(this);
            // A late photo-load settle must not acknowledge title/tag edits made after load.
            Bar.Changed += NotifyEdited;
            AttachPageNavigation();
            OpeningStage?.Invoke("native XAML ready");
            FontButton.ToolTipOpening += FontButton_ToolTipOpening;
            // Note editors are hosted inside EditorWorkspaceWindow (never shown as their own
            // window). Do not attach ShellWindowChrome here — that would nest a second caption.
            InitializeEditorFormattingOptions();
            OpeningStage?.Invoke("formatting choices ready");
            InitializeEditorUiPreferences();
            OpeningStage?.Invoke("preferences ready");
            UpdateCounter();
            StudyRun.CurrentChanged += ShowConvert;
            ApplyEditorTextLayout();
            UpdateEditorToolButtonStates();
            InitializeListToolbar();
            FindBar.Editor = () => _protectedWebContent || _webEditorFailed || _webEditor is not { IsReady: true } surface ? null : surface;
            FindBar.SelectionText = () => ScribDoc.Text(_webToolbarState?["selectionText"]);
            FindBar.RevealRow = FindReplaceRow;
            FindBar.OpenChanged += UpdateEditorToolButtonStates;
            RootGrid.PreviewKeyDown += RootGrid_PreviewKeyDown;
            Loaded += NoteEditorWindow_Loaded;
            RootGrid.Loaded += NoteEditorWindow_Loaded;
            AiFeatureGate.Changed += OnAiSwitched;
            ShowConvert();

            ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
            OpeningStage?.Invoke("native constructor ready");
        }

        private void InitializeEditorUiPreferences()
        {
            var settings = AppSettingsService.Load();
            _measurementUnitSystem = MeasurementUnitService.Resolve(settings.MeasurementUnitSystem);
            ApplySpellCheckPreference(settings.EnableSpellCheck);
            _lineSpacingMultiplier = NormalizeLineSpacingMultiplier(settings.StartingLineSpacing);
            _indentSize = NormalizeIndentSize(settings.PreferredIndentSize);
            SetFontPanelOpen(settings.IsEditorFontPanelOpen, animate: false, persist: false);
        }

        private void UpdateEditorToolButtonStates()
        {
            EditorChromeContext.SetIsActive(FontButton, _isFontPanelOpen);
            EditorChromeContext.SetIsActive(SearchButton, FindBar.IsOpen);
        }

        public void ApplyMeasurementUnitSystemPreference(string unitSystem)
        {
            var normalized = MeasurementUnitService.Resolve(unitSystem);
            if (string.Equals(_measurementUnitSystem, normalized, StringComparison.Ordinal))
                return;

            _measurementUnitSystem = normalized;
        }

        public UIElement? DetachEditorContentForHosting()
        {
            // Peel accidental chrome first, then unwrap FeatureWindowShell so the tabs window
            // (which already has chrome + FeatureWindowShell) does not get a nested caption/frame.
            var content = Services.ShellWindowChrome.DetachContent(this);
            if (content is Controls.FeatureWindowShell shell)
            {
                var body = shell.Body as UIElement;
                shell.Body = null!;
                return body;
            }

            return content;
        }

        public void DisposeHostedEditor()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _webOutputCancellation?.Cancel();
            _noteAudio?.Dispose(); _noteAudio = null;
            _recoverySnapshot?.Dispose();
            _recoverySnapshot = null;
            Animations.MotionPolicy.Changed -= OnWebMotionChanged;
            LocalizationService.CultureChanged -= OnWebCultureChanged;
            _embeddedNotes?.Dispose();
            if (_webEditor is not null) WebEditorSpare.ReleaseParking(_webEditor);
            _webEditor?.Dispose();

            FindBar.Stop();
            Loaded -= NoteEditorWindow_Loaded;
            RootGrid.Loaded -= NoteEditorWindow_Loaded;
            RootGrid.PreviewKeyDown -= RootGrid_PreviewKeyDown;
            FontButton.ToolTipOpening -= FontButton_ToolTipOpening;
            ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
            StudyRun.CurrentChanged -= ShowConvert;
            AiFeatureGate.Changed -= OnAiSwitched;
        }

        private Window GetDialogOwnerWindow()
        {
            return _workspaceOwner ?? Window.GetWindow(RootGrid) ?? Application.Current.MainWindow ?? this;
        }

        private void SearchButton_Click(object sender, RoutedEventArgs e) => FindBar.Toggle();

        private void RootGrid_PreviewKeyDown(object sender, KeyEventArgs e) => FindBar.HandleKey(e);

        private void ShowPersistentStatusIndicator(string message)
        {
            AnimateStatusIndicatorRow(expand: true);
            UiMotion.Clear(StatusIndicatorText, UIElement.OpacityProperty);
            StatusIndicatorText.Text = message;
            StatusIndicatorText.Visibility = Visibility.Visible;
            StatusIndicatorText.Opacity = 0;
            UiMotion.Fade(StatusIndicatorText, 1, 120, UiMotion.OutQuad);
        }

        private void AnimateStatusIndicatorRow(bool expand)
        {
            if (StatusIndicatorRow is null) return;
            var target = expand ? StatusIndicatorExpandedHeight : 0;
            UiMotion.AnimateRowHeight(StatusIndicatorRow, StatusIndicatorRow, StatusIndicatorRow.ActualHeight,
                target, 160);
        }

        // Save data TO a NoteDocument
        public void SaveToDocument(NoteDocument document, bool exact = true)
        {
            ArgumentNullException.ThrowIfNull(document);
            SaveWebEditorDocument(document, exact);
        }

        private static byte[]? TryExtractPngBytes(IDataObject data)
        {
            // 1. Raw PNG bytes first: browsers and screenshot tools put the PNG on the
            // clipboard, and decoding those bytes preserves the pixels and alpha exactly
            // (the legacy Bitmap/HBitmap conversion can render 32bpp alpha as transparent).
            if (data.GetDataPresent("PNG"))
            {
                var png = data.GetData("PNG") switch
                {
                    byte[] bytes => bytes,
                    MemoryStream memory => memory.ToArray(),
                    Stream stream => CopyToArray(stream),
                    _ => null
                };
                if (png is { Length: > 0 })
                    return png;
            }

            // 2. Raw DIB bytes as a last-resort alpha-safe decode (synthesize a BMP header and
            // let the BmpBitmapDecoder handle the pixel format instead of the HBitmap path).
            if (data.GetDataPresent(DataFormats.Dib))
            {
                var dib = data.GetData(DataFormats.Dib) switch
                {
                    byte[] bytes => bytes,
                    MemoryStream memory => memory.ToArray(),
                    Stream stream => CopyToArray(stream),
                    _ => null
                };
                if (dib is { Length: > 14 } && TryDecodeDibAsBmp(dib) is { } dibImage)
                    return EncodePng(dibImage);
            }

            // 3. The WPF BitmapSource path - the app's own copy and most apps.
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource wpfBitmap)
                return EncodePng(wpfBitmap);

            // 4. The system clipboard's canonical image machinery (handles the HBitmap path).
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } fallback)
                return EncodePng(fallback);

            return null;
        }

        /// <summary>
        /// Decodes a raw DIB (device-independent bitmap, no file header) by wrapping it in a
        /// BITMAPFILEHEADER and running it through the WPF BmpBitmapDecoder - the DIB's own
        /// pixel format and alpha survive, unlike the clipboard HBitmap conversion.
        /// </summary>
        private static BitmapSource? TryDecodeDibAsBmp(byte[] dib)
        {
            try
            {
                if (dib.Length < 14)
                    return null;

                const int fileHeaderSize = 14;
                var bmp = new byte[dib.Length + fileHeaderSize];
                bmp[0] = (byte)'B';
                bmp[1] = (byte)'M';
                BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
                BitConverter.GetBytes(fileHeaderSize).CopyTo(bmp, 10);
                Array.Copy(dib, 0, bmp, fileHeaderSize, dib.Length);

                using var stream = new MemoryStream(bmp);
                var decoder = new BmpBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                return decoder.Frames.Count > 0 ? decoder.Frames[0] : null;
            }
            catch
            {
                return null;
            }
        }

        private static byte[]? EncodePng(BitmapSource source)
        {
            // Convert to straight alpha (Pbgra32) before the PNG encode: a premultiplied source
            // (Bgra32) can render as fully transparent in the resulting image.
            BitmapSource encodeSource = source;
            if (source.Format != PixelFormats.Pbgra32)
            {
                try
                {
                    encodeSource = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
                }
                catch
                {
                    encodeSource = source;
                }
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(encodeSource));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        private static byte[] CopyToArray(Stream stream)
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        private int ResolveEditorIndentSpaceCount()
        {
            var typography = ResolveCurrentSelectionTypography();
            var font = CreateEditorFontFamily(typography.FontFamily);
            var size = NormalizeEditorFontSize(typography.FontSize);
            var space = new FormattedText(" ", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Transparent, VisualTreeHelper.GetDpi(RootGrid).PixelsPerDip);
            return Math.Clamp((int)Math.Round(_indentSize / Math.Max(1, space.WidthIncludingTrailingWhitespace)), 1, MaximumInsertedIndentSpaces);
        }

        private bool HasUnsavedChanges() => !_isLoadingDocument && Saved.Differs;
        private SavedState Saved => field ??= new(GetEditorSnapshot);
        private void MarkCurrentStateSaved() => Saved.Capture()();

        private void NotifyEdited() { if (!_isLoadingDocument) WorkspaceStateChanged?.Invoke(); }

        private string GetEditorSnapshot()
        {
            return string.Join(
                '\u001F',
                Bar.TitleBox.Text,
                string.Join('\u001E', Bar.Tags),
                GetPrimaryFontFamily(_editorFontFamily.Source),
                _editorFontSize.ToString(CultureInfo.InvariantCulture),
                Bar.AreTagsOpen.ToString(),
                _editorChangeVersion.ToString(CultureInfo.InvariantCulture));
        }

        // Set the current document being edited
        public void SetCurrentDocument(NoteDocument document)
        {
            _currentDocument = document;
            MarkCurrentStateSaved();
        }

        private void UndoButton_Click(object sender, RoutedEventArgs e)
        {
            SendWebEditorCommand(EditorCommand.Undo);
        }

        private void RedoButton_Click(object sender, RoutedEventArgs e)
        {
            SendWebEditorCommand(EditorCommand.Redo);
        }

        private void OpenEditHistory()
        {
            if (_currentDocument == null)
                return;

            // What was typed last belongs to the versions too.
            if (HasUnsavedChanges()) _workspaceSave?.Invoke(saved => { if (saved && !_isDisposed) RestoreVersion(); });
            else RestoreVersion();
        }

        private void RestoreVersion()
        {
            if (Views.EditHistoryWindow.Choose(GetDialogOwnerWindow(), _currentDocument!.EditHistory, NoteVersionText, VersionsSince) is not { } version)
                return;

            if (version.Content is not { } content)
            {
                ShowStatusIndicator(LocalizationService.GetString("VersionUnreadable"));
                return;
            }
            if (!ApplyWebEditorContent(content, version.Format, version.Images ?? _currentDocument.Images)) return;
            if (version.Title is { } title) Bar.TitleBox.Text = title;
            if (version.Tags is { } tags) Bar.SetTags(tags);
            // A step of its own: what it replaces becomes a version, whatever is kept already.
            VersionsSince = DateTime.UtcNow;
            _workspaceSave?.Invoke(saved => { if (saved && !_isDisposed) ShowStatusIndicator(LocalizationService.GetString("VersionRestored")); });
        }

        private static async Task<string?> NoteVersionText(DocumentVersion version)
        {
            var modern = version.Format == ScribDoc.Format;
            var (content, text) = await Task.Run(() =>
            {
                var content = version.Content;
                return (content, content is null || !modern ? null
                    : content.Length > ScribDoc.LongLength && ScribDoc.Start(content) is { } start ? ScribDocText.Plain(start) : NoteContentReader.Plain(content, version.Format));
            });
            // The formats of the old editor are read with its document, on the screen's thread.
            return content is null || modern ? text : NoteContentReader.Plain(content, version.Format);
        }

        private bool ApplyContentToEditor(string? content, string? format = null)
        {
            return ApplyWebEditorContent(content, format);
        }

        private void ShowStatusIndicator(string message)
        {
            ShowPersistentStatusIndicator(message);

            UiMotion.Run(
                StatusIndicatorText,
                new[]
                {
                    UiMotion.Track(
                        800,
                        UiMotion.OutQuad,
                        1,
                        0,
                        value => StatusIndicatorText.Opacity = value,
                        () =>
                        {
                            StatusIndicatorText.Visibility = Visibility.Collapsed;
                            StatusIndicatorText.Text = string.Empty;
                            AnimateStatusIndicatorRow(expand: false);
                        },
                        startDelayMs: 1150)
                });
        }

        private void FontSettings_Click(object sender, RoutedEventArgs e)
        {
            SetFontPanelOpen(!_isFontPanelOpen, animate: true);
            UpdateFontButtonText();
        }

        private void SetFontPanelOpen(bool isOpen, bool animate, bool persist = true)
        {
            _isFontPanelOpen = isOpen;
            if (persist)
            {
                SaveEditorFontPanelPreference(isOpen);
                PersistCurrentDocumentEditorUiState();
            }

            UpdateEditorToolButtonStates();

            if (isOpen)
                SyncFontSelectorsFromSelection();

            if (!animate)
            {
                UiMotion.AnimateLayoutReveal(FontPanel, isOpen, animate: false, row: FontPanelRow);
                FontPanelRow.Height = isOpen ? GridLength.Auto : new GridLength(0);
                return;
            }

            if (isOpen)
                FontPanel.Visibility = Visibility.Visible;

            UiMotion.AnimateLayoutReveal(FontPanel, isOpen, () =>
            {
                if (isOpen && _isFontPanelOpen)
                {
                    UiMotion.Clear(FontPanelRow, RowDefinition.HeightProperty);
                    FontPanelRow.Height = GridLength.Auto;
                }
                else if (!isOpen && !_isFontPanelOpen)
                    FontPanel.Visibility = Visibility.Collapsed;
            }, row: FontPanelRow);
        }

        private static IReadOnlyList<NoteCardViewModel> ResolveNoteLinkOptions()
        {
            if (Application.Current.MainWindow?.DataContext is not MainViewModel mainViewModel)
                return Array.Empty<NoteCardViewModel>();

            return mainViewModel.Notes.Items;
        }

        private void ActivateHyperlink(Hyperlink hyperlink)
        {
            try
            {
                var uri = hyperlink.NavigateUri;
                if (uri is null)
                    return;

                if (string.Equals(uri.Scheme, InternalNoteLinkScheme, StringComparison.OrdinalIgnoreCase))
                {
                    NavigateToInternalNote(uri);
                    return;
                }

                OpenOutside(uri);
            }
            catch (Exception ex)
            {
                CrashLog.Append("ActivateHyperlink", ex);
            }
        }

        /// <summary>A web or mail address opens in the program Windows has for it.</summary>
        internal static void OpenOutside(Uri uri)
        {
            try { Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true }); }
            catch (Exception ex) { CrashLog.Append("OpenOutside", ex); }
        }

        /// <summary>A link to a trashed or deleted note resolves to null via FindNoteById (which
        /// only searches the active Notes collection) and no-ops here by design - but a dead click
        /// otherwise looks like a bug, so this surfaces a brief status message instead of staying
        /// fully silent.</summary>
        private void NavigateToInternalNote(Uri uri)
        {
            if (!Guid.TryParse(uri.Host, out var targetId))
                return;

            if (Application.Current.MainWindow is not MainWindow mainWindow || mainWindow.DataContext is not MainViewModel mainViewModel)
                return;

            var targetNote = mainViewModel.Notes.Find(targetId);
            if (targetNote is null)
            {
                ShowStatusIndicator(LocalizationService.GetString("InsertLinkTargetNoteMovedToTrash"));
                return;
            }

            mainWindow.OpenNoteById(mainViewModel, targetId);
            if (Guid.TryParse(uri.Fragment.TrimStart('#'), out var blockId)
                && mainWindow.EditorWorkspace.Window?.Sessions.FirstOrDefault(s => s.Key.Id == targetId)?.Editor is NoteEditorWindow targetEditor)
                targetEditor.NavigateToBlock(blockId);
        }
        private void InsertTableButton_Click(object sender, RoutedEventArgs e)
        {
            OpenWebTableTools();
        }

        private void OpenTableSizePicker()
        {
            TableSizePickerPopup.PlacementTarget = InsertTableButton.IsVisible ? InsertTableButton : InsertMenuButton;
            TableSizePickerGrid.Select(DefaultInsertedTableRows, DefaultInsertedTableColumns, animate: false);
            TableSizePickerPopup.IsOpen = true;
        }

        private void TableSizePickerPopup_Opened(object? sender, EventArgs e) => TableSizePickerGrid.Focus();

        private void TableSizePicker_SelectionChanged(object? sender, EventArgs e)
            => TableSizePickerLabel.Text = TableSizePickerGrid.SelectionLabel;

        private void TableSizePicker_InsertRequested(object? sender, EventArgs e)
        {
            var rows = TableSizePickerGrid.Rows;
            var columns = TableSizePickerGrid.Columns;
            TableSizePickerPopup.IsOpen = false;
            InsertTableOfSize(rows, columns);
        }

        private void TableSizePicker_DismissRequested(object? sender, EventArgs e)
        {
            TableSizePickerPopup.IsOpen = false;
            InsertTableButton.Focus();
        }

        private void InsertTableOfSize(int rows, int columns)
        {
            WebTableCommand(TableAction.Insert, new System.Text.Json.Nodes.JsonObject { ["rows"] = rows, ["columns"] = columns });
        }

        private static void OpenButtonContextMenu(Button button)
        {
            if (button.ContextMenu == null)
                return;

            UiMotion.OpenContextMenu(button.ContextMenu, button);
        }

        private void ListBulletDiscMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Disc);

        private void ListBulletCircleMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Circle);

        private void ListBulletSquareMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Square);

        private void ListNumberDecimalMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.Decimal);

        private void ListNumberLowerLatinMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.LowerLatin);

        private void ListNumberUpperRomanMenuItem_Click(object sender, RoutedEventArgs e)
            => ApplyListStyle(TextMarkerStyle.UpperRoman);


        private static void SaveEditorFontPanelPreference(bool isOpen)
        {
            var settings = AppSettingsService.Load();
            settings.IsEditorFontPanelOpen = isOpen;
            AppSettingsService.Save(settings);
        }

        private void PersistCurrentDocumentEditorUiState()
        {
            if (_currentDocument == null)
                return;

            var mainViewModel = Application.Current.MainWindow?.DataContext as MainViewModel;
            // How the note is looked at, not what it says: the library's own copy takes it at once, without a new version.
            foreach (var document in new[] { _currentDocument, mainViewModel?.Notes.Find(_currentDocument.Id)?.Document })
            {
                if (document is null) continue;
                document.IsEditorFontPanelOpen = _isFontPanelOpen;
                document.IsEditorTagsPanelOpen = Bar.AreTagsOpen;
                document.IsFullWidth = _isFullWidth;
                document.SpellCheckLanguages = _chosenLanguages;
            }
            mainViewModel?.Notes.Save();
        }

        private void OpenFromFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Filter = LocalizationService.GetString("OpenFileDialogFilter");
            if (dlg.ShowDialog() != true)
                return;

            var path = dlg.FileName;
            try
            {
                if (NoteFileService.IsNotePackagePath(path))
                {
                    if (!ImportNotePackageIntoEditor(NoteFileService.LoadNotePackage(path))) return;
                }
                else
                {
                    if (!ApplyContentToEditor(NoteFileService.LoadEditorContentFromFile(path))) return;
                }

                ApplyEditorTextLayout();
                MarkEditorContentChanged();
                NotifyEdited();
                UpdateCounter();
            }
            catch (Exception ex)
            {
                ModernDialog.ShowError(GetDialogOwnerWindow(), LocalizationService.GetString("Error"),
                    $"{LocalizationService.GetString("FailedToOpenFile")}\n\n{ex.Message}");
            }
        }

        private bool ImportNotePackageIntoEditor(NoteDocument document)
        {
            if (_isWebEditorLoading || _protectedWebContent || _webEditor is not { IsReady: true }) return false;
            var read = NoteContentReader.Read(document);
            if (read.Document is null) { ShowStatusIndicator(LocalizationService.GetString("WebEditorUnsupportedReplacement")); return false; }
            NotePackageMedia.Materialize(document, WebEditorHost.MediaDirectory);
            if (!ApplyWebEditorContent(document.Content, document.ContentFormat, document.Images, document)) return false;
            Bar.TitleBox.Text = document.Title;
            Bar.SetTags(document.Tags);
            _editorFontFamily = CreateEditorFontFamily(document.FontFamily);
            _editorFontSize = NormalizeEditorFontSize(document.FontSize);
            _isFullWidth = document.IsFullWidth;
            _chosenLanguages = document.SpellCheckLanguages;
            if (document.LineSpacing is { } spacing) _lineSpacingMultiplier = NormalizeLineSpacingMultiplier(spacing);
            SyncWebLineSpacing(read.Document);
            SetFontPanelOpen(document.IsEditorFontPanelOpen ?? _isFontPanelOpen, animate: false);
            Bar.ShowTags(document.IsEditorTagsPanelOpen ?? false, animate: false);
            SyncFontSelectorsFromSelection();
            PostWebEditorOptions();
            if (_currentDocument is not null) _currentDocument.SourceContentHash = document.SourceContentHash ?? NoteContentReader.Hash(document.Content);
            if (NotePackageMedia.Missing(document, WebEditorHost.MediaDirectory) > 0) ShowStatusIndicator(LocalizationService.GetString("NotePasteMissingPictures"));
            return true;
        }

        private async void InsertPictureButton_Click(object sender, RoutedEventArgs e)
        {
            await InsertWebPictureAsync();
        }

        private void UpdateInsertCaptionAvailability()
        {
            if (InsertCaptionButton is null) return;
            UpdateWebPictureToolbar();
            UpdateSelectionToolsGroup();
        }

        private void InsertCaptionButton_Click(object sender, RoutedEventArgs e)
        {
            _ = WebPictureActionAsync("caption");
        }

        private void PaintSelectedImage_Click(object sender, RoutedEventArgs e)
        {
            _ = WebPictureActionAsync("paint");
        }

        private double _zoomLevel = 1.0;

        private bool _isFullWidth;

        private sealed class AiModelDownloadException : Exception
        {
            public AiModelDownloadException(string message, Exception innerException)
                : base(message, innerException)
            {
            }
        }

    }
}
