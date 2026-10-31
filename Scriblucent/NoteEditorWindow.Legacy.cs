using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using Scriblucent.Services;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private bool _legacyTextSurfaceInitialized;

    // Compatibility is initialized only when the note actually needs the WPF text surface.
    private void InitializeLegacyTextSurface()
    {
        if (_legacyTextSurfaceInitialized) return;
        _legacyTextSurfaceInitialized = true;
        // Spell check picks its dictionary from the effective Language - the editor's Content
        // gets reparented into EditorWorkspaceWindow's tree (see that window's host.Content
        // swap), so setting it on this Window instance wouldn't survive; set it directly on
        // the RichTextBox instead.
        ContentTextBox.Language = XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag);
        // The flow has its own language default. WPF's first input-language change
        // can clear pending font formatting, so initialize it from the active keyboard.
        // Saved language values on runs and spans continue to take precedence.
        ContentTextBox.Document.Language = XmlLanguage.GetLanguage(
            InputLanguageManager.Current.CurrentInputLanguage.IetfLanguageTag);
        ContentTextBox.IsDocumentEnabled = true;
        // IsDocumentEnabled also makes Hyperlinks raise RequestNavigate on click - always handle
        // it ourselves so unknown schemes (scriblucent-note://) and default navigation cannot crash.
        ContentTextBox.AddHandler(
            Hyperlink.RequestNavigateEvent,
            new System.Windows.Navigation.RequestNavigateEventHandler(ContentTextBox_HyperlinkRequestNavigate),
            handledEventsToo: true);
        ContentTextBox.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, ContentTextBox_CopyExecuted, ContentTextBox_CopyCanExecute));
        ContentTextBox.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, ContentTextBox_CutExecuted, ContentTextBox_CutCanExecute));
        ContentTextBox.AddHandler(
            FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler(ContentTextBox_RequestBringIntoView),
            handledEventsToo: true);
        DataObject.AddPastingHandler(ContentTextBox, ContentTextBox_Pasting);
        ContentTextBox.PreviewMouseDown += ContentTextBox_PreviewMouseDown;
        ContentTextBox.PreviewKeyDown += ContentTextBox_HyperlinkHintPreviewKeyDown;
        ContentTextBox.PreviewKeyUp += ContentTextBox_HyperlinkHintPreviewKeyUp;
        ContentTextBox.AddHandler(CommandManager.PreviewExecutedEvent,
            new ExecutedRoutedEventHandler(ContentTextBox_PreviewSelectionCommand), handledEventsToo: true);
        // The static Cut/Copy/Paste menu is set via XAML; captured here so
        // ContentTextBox_ContextMenuOpening can restore it after showing a dynamic
        // spell-check suggestions menu for a right-click that landed on a misspelled word.
        _defaultContentTextBoxContextMenu = ContentTextBox.ContextMenu;
        InitializeTableEditing();
        InitializeListEditing();
        ContentTextBox.ContextMenuOpening += ContentTextBox_ContextMenuOpening;
        _floatingImages.Attach(FloatingImageOverlay, ContentTextBox, EditorSurface);
        _floatingImages.ImagesChanged += (_, _) =>
        {
            ApplyEditorEdgeSpacing();
            MarkEditorContentChanged();
            UpdateEditedIndicator();
            _wrapLayout?.ScheduleApply();
        };
        // Live text reflow while an image is being dragged/resized (Word-style), throttled
        // inside the engine; the gesture end re-runs through ImagesChanged above.
        _floatingImages.ImagesGeometryChanging += (_, _) => _wrapLayout?.ScheduleApplyLive();

        // Photo context-menu actions (the window owns the clipboard and the file dialog).
        _floatingImages.CopyRequested += FloatingImages_CopyRequested;
        _floatingImages.CutRequested += FloatingImages_CutRequested;
        _floatingImages.ChangePictureRequested += FloatingImages_ChangePictureRequested;
        _floatingImages.CaptionRequested += FloatingImages_CaptionRequested;
        _floatingImages.PaintRequested += FloatingImages_PaintRequested;
        _floatingImages.SelectionChanged += (_, _) =>
        {
            UpdateInsertCaptionAvailability();
            if (_floatingImages.SelectedImageId is not null) UpdateFormattingToolbarState();
            ScheduleSelectionChromeRefresh();
        };
        UpdateInsertCaptionAvailability();

        // Square text wrap around floating images (paragraph lane margins, recomputed on
        // text/size changes and cleared before any content serialization).
        _wrapLayout = new NoteWrapLayoutEngine(ContentTextBox, EditorSurface, _floatingImages);

        if (RootGrid.IsLoaded) AttachContentScrollViewer();
    }
}