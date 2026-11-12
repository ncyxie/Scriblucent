using System.IO;
using System.Printing;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;

namespace Scriblucent;

/// <summary>
/// Everything that leaves the editor: PDF, print, RTF, plain text and note packages. The work is
/// in NoteOutput (the page laid out for paper), PortableRichText and NoteFileService; this part
/// asks for the path and the options and reports the result.
/// </summary>
public partial class NoteEditorWindow
{
    private static readonly HashSet<Window> ActiveNoteOutputs = [];

    private void ExportPdfButton_Click(object sender, RoutedEventArgs e) => _ = ExportWebPdfAsync();
    private void ExportRtfMenuItem_Click(object sender, RoutedEventArgs e) => _ = ExportWebRichTextAsync();
    private void ExportNotePackageMenuItem_Click(object sender, RoutedEventArgs e) => _ = ExportWebPackageAsync();
    private void PrintButton_Click(object sender, RoutedEventArgs e) => _ = PrintWebNoteAsync();

    /// <summary>Plain text, also for a note shown read-only, from its stored content.</summary>
    private void ExportTextMenuItem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryChooseExportPath("ExportTextDialogFilter", ".txt", out var path)) return;
            NoteFileService.SavePlainText(path, ExportText());
            ReportWebOutput(0, "ExportComplete", attachments: _webEditor?.Mirror is { } textSnapshot && ScribDocFiles.Attachments(ScribDoc.Parse(textSnapshot.Content)).Count > 0);
        }
        catch (Exception error)
        {
            ModernMessageBox.Show(LocalizationService.GetString("FailedToExport") + "\n\n" + error.Message, LocalizationService.GetString("ExportError"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string ExportText()
    {
        if (!FlushWebEditor()) throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        return _protectedWebContent ? ProtectedWebEditorText()
            : ScribDocText.Export(ScribDoc.Parse(_webEditor?.Mirror?.Content), _webEditor?.Mirror?.PictureLayout);
    }

    private bool TryChooseExportPath(string filterResourceKey, string defaultExtension, out string path)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            AddExtension = true,
            DefaultExt = defaultExtension,
            FileName = NoteFileService.CreateSafeFileName(TitleTextBox.Text, LocalizationService.GetString("NewNoteTitle")),
            Filter = LocalizationService.GetString(filterResourceKey),
            Title = LocalizationService.GetString("Export")
        };
        path = dialog.ShowDialog(GetDialogOwnerWindow()) == true ? dialog.FileName : string.Empty;
        return path.Length > 0;
    }
    private CancellationTokenSource? _webOutputCancellation;

    private async Task RunWebOutputAsync(Func<NoteOutputSnapshot, CancellationToken, Task> operation)
    {
        if (_webEditorFailed || _protectedWebContent)
        {
            ShowStatusIndicator(LocalizationService.GetString("WebEditorUnsupportedReplacement"));
            return;
        }
        var owner = GetDialogOwnerWindow();
        if (!ActiveNoteOutputs.Add(owner)) { ShowStatusIndicator(LocalizationService.GetString("NoteOutputBusy")); return; }
        using var cancellation = new CancellationTokenSource(); _webOutputCancellation = cancellation;
        try
        {
            if (_isWebEditorLoading || _webEditor is not { IsReady: true } surface) throw new InvalidOperationException(LocalizationService.GetString("WebEditorStillOpening"));
            var generation = surface.DocumentGeneration; await surface.FlushAsync();
            if (_isDisposed || generation != surface.DocumentGeneration || !ReferenceEquals(surface, _webEditor)) return;
            using var snapshot = new NoteOutputSnapshot(CreateExportNoteDocument(selfContained: false, flush: false), WebEditorOptions(), WebEditorHost.MediaDirectory, _webEditor?.Mirror?.PictureLayout);
            await operation(snapshot, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_isDisposed && !cancellation.IsCancellationRequested)
                ModernMessageBox.Show(LocalizationService.GetString("FailedToExport") + "\n\n" + error.Message, LocalizationService.GetString("ExportError"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { ActiveNoteOutputs.Remove(owner); if (ReferenceEquals(_webOutputCancellation, cancellation)) _webOutputCancellation = null; }
    }

    private Task ExportWebPdfAsync() => RunWebOutputAsync(async (snapshot, token) =>
    {
        var settings = AppSettingsService.Load();
        var options = new NotePdfOptionsDialog(settings.NotePdfPaper, settings.NotePdfLandscape) { Owner = GetDialogOwnerWindow() };
        if (options.ShowDialog() != true || !TryChooseExportPath("ExportPdfDialogFilter", ".pdf", out var path)) return;
        var page = NotePage.Pdf(options.Paper, options.Landscape);
        using var output = await NoteOutput.PrepareAsync(snapshot, page, true, token);
        await output.SavePdfAsync(path, page, token);
        settings = AppSettingsService.Load(); settings.NotePdfPaper = options.Paper; settings.NotePdfLandscape = options.Landscape; AppSettingsService.Save(settings);
        ReportWebOutput(output.MissingPictures, "PdfExportComplete");
    });

    private Task ExportWebRichTextAsync() => RunWebOutputAsync(async (snapshot, token) =>
    {
        if (!TryChooseExportPath("ExportRtfDialogFilter", ".rtf", out var path)) return;
        var doc = ScribDoc.Parse(snapshot.Note.Content);
        var rtf = await PortableRichText.CreateAsync(doc, snapshot.Note, snapshot.MediaDirectory, snapshot.PictureLayout, ScribDoc.Number(snapshot.Options["lineSpacingMultiplier"]) ?? 1);
        token.ThrowIfCancellationRequested(); await Task.Run(() => PortableRichText.Write(path, rtf, token), token);
        ReportWebOutput(CountMissingPictures(snapshot), "ExportComplete", attachments: snapshot.Note.Attachments.Count > 0);
    });

    private Task ExportWebPackageAsync() => RunWebOutputAsync(async (snapshot, token) =>
    {
        if (!TryChooseExportPath("ExportNotePackageDialogFilter", ".scribnote", out var path)) return;
        await Task.Run(() => NoteFileService.SaveNotePackage(path, snapshot.Note, snapshot.MediaDirectory, token), token);
        ReportWebOutput(CountMissingPictures(snapshot), "ExportComplete");
    });

    private static int CountMissingPictures(NoteOutputSnapshot snapshot) => NotePackageMedia.Missing(snapshot.Note, snapshot.MediaDirectory);
    private void ReportWebOutput(int missing, string message, bool attachments = false)
    {
        if (_isDisposed) return;
        var text = LocalizationService.GetString(message);
        if (attachments) text += "\n\n" + LocalizationService.GetString("NoteAttachmentExportNotice");
        if (missing > 0) text += "\n\n" + string.Format(LocalizationService.GetString("NoteOutputMissingPictures"), missing);
        ModernMessageBox.Show(text, LocalizationService.GetString("Success"), MessageBoxButton.OK, missing > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private Task PrintWebNoteAsync() => RunWebOutputAsync(async (snapshot, token) =>
    {
        var dialog = new System.Windows.Controls.PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var ticket = dialog.PrintTicket; var media = ticket.PageMediaSize;
        var fallback = NotePage.Pdf(NotePage.RegionalPaper(), false);
        var page = new NotePage(media?.Width ?? fallback.Width, media?.Height ?? fallback.Height,
            ticket.PageOrientation is PageOrientation.Landscape or PageOrientation.ReverseLandscape);
        using var output = await NoteOutput.PrepareAsync(snapshot, page, false, token);
        var settings = output.Settings(page); settings.PrinterName = dialog.PrintQueue.FullName;
        settings.Copies = Math.Max(1, ticket.CopyCount ?? 1);
        settings.Collation = ticket.Collation switch { Collation.Collated => CoreWebView2PrintCollation.Collated, Collation.Uncollated => CoreWebView2PrintCollation.Uncollated, _ => CoreWebView2PrintCollation.Default };
        settings.ColorMode = ticket.OutputColor switch { OutputColor.Color => CoreWebView2PrintColorMode.Color, OutputColor.Grayscale or OutputColor.Monochrome => CoreWebView2PrintColorMode.Grayscale, _ => CoreWebView2PrintColorMode.Default };
        settings.Duplex = ticket.Duplexing switch
        {
            Duplexing.TwoSidedLongEdge => CoreWebView2PrintDuplex.TwoSidedLongEdge,
            Duplexing.TwoSidedShortEdge => CoreWebView2PrintDuplex.TwoSidedShortEdge,
            Duplexing.OneSided => CoreWebView2PrintDuplex.OneSided,
            _ => CoreWebView2PrintDuplex.Default
        };
        token.ThrowIfCancellationRequested();
        using var cancel = token.Register(() => Dispatcher.BeginInvoke(output.Dispose));
        var result = await output.Surface.Core!.PrintAsync(settings); token.ThrowIfCancellationRequested();
        if (result != CoreWebView2PrintStatus.Succeeded) throw new IOException(LocalizationService.GetString("FailedToPrintNote"));
        ReportWebOutput(output.MissingPictures, "DocumentSentToPrinter");
    });

}
