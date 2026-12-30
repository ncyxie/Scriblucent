using System.IO;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services.Import;

internal sealed record NoteFileImportResult(List<NoteDocument> Notes, List<string> Errors, int Skipped);

internal static class NoteFileImport
{
    internal static NoteFileImportResult Prepare(IReadOnlyList<string> paths, AppSettings settings,
        IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        var notes = new List<NoteDocument>();
        var errors = new List<string>();
        var skipped = 0;
        // Only this batch owns this directory. The library is untouched until commit.
        var stage = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Scriblucent-import-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(stage);
        try
        {
            for (var i = 0; i < paths.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var path = paths[i];
                try
                {
                    NoteDocument note;
                    if (NoteFileService.IsNotePackagePath(path)) note = NoteFileService.ReadNotePackage(path);
                    else
                    {
                        if (string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
                        {
                            note = NoteImport.ConvertFile(path, stage);
                            note.Images = ScribDocImages.Attachments(ScribDoc.Parse(note.Content), stage, selfContained: true);
                            foreach (var file in note.Attachments) file.Data = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(stage, file.DataFilePath)));
                        }
                        else
                        {
                            var content = NoteFileService.LoadEditorContentFromFile(path);
                            if (string.IsNullOrWhiteSpace(content)) { skipped++; continue; }
                            note = new NoteDocument { Title = Path.GetFileNameWithoutExtension(path), Content = content,
                                SourceContentHash = NoteContentReader.Hash(content) };
                        }
                        note.FontFamily = string.IsNullOrWhiteSpace(settings.PreferredFontFamily) ? "Calibri" : settings.PreferredFontFamily;
                        note.FontSize = settings.StartingFontSize;
                        note.IndentSize = settings.PreferredIndentSize > 0 ? settings.PreferredIndentSize : 48;
                        note.LineSpacing = settings.StartingLineSpacing;
                    }
                    notes.Add(note);
                }
                catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
                { errors.Add(Path.GetFileName(path) + ": " + error.Message); }
                finally { progress?.Report((i + 1d) / paths.Count); }
            }
            cancellation.ThrowIfCancellationRequested();
            return new(notes, errors, skipped);
        }
        finally { Directory.Delete(stage, recursive: true); }
    }
}
