using System.IO;
using System.Text.Json;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>Notes: pages, whose texts and earlier versions have files of their own. What standing
/// under one another asks for is in <see cref="NotesLibrary"/>.</summary>
internal sealed class NoteKind : LibraryKind<NoteDocument, NoteCardViewModel>
{
    internal override EditorDocumentKind Document => EditorDocumentKind.Note;
    internal override DashboardMotionScope Scope => DashboardMotionScope.Notes;
    internal override string FileName => "notes.json";
    internal override string? HistoryName => null;

    internal override string UntitledKey => "Untitled";
    internal override string CountFormatKey => "SubpageCountFormat";
    internal override string EmptyPromptKey => "NotesEmptyDashboardPrompt";

    internal override LibrarySections ReadSections(AppSettings settings) => new()
    {
        GroupsVisible = settings.IsGroupsSectionVisible,
        UngroupedVisible = settings.IsUngroupedSectionVisible, UngroupedExpanded = settings.IsUngroupedSectionExpanded,
        GroupsFirst = settings.IsGroupsFirst, Sort = settings.NoteSortOptionKey
    };

    internal override void WriteSections(AppSettings settings, in LibrarySections sections)
    {
        settings.IsGroupsSectionVisible = sections.GroupsVisible;
        settings.IsUngroupedSectionVisible = sections.UngroupedVisible; settings.IsUngroupedSectionExpanded = sections.UngroupedExpanded;
        settings.IsGroupsFirst = sections.GroupsFirst; settings.NoteSortOptionKey = sections.Sort;
    }

    internal override LibraryFile<NoteDocument>? ReadStore(Stream stream)
        => JsonSerializer.Deserialize<NotesStoreData>(stream) is { Notes: not null } store
            ? new(store.Notes, store.TrashedNotes ?? [], store.Groups ?? [], store.ManualOrder) : null;

    internal override object MakeStore(LibraryFile<NoteDocument> file)
        => new NotesStoreData { ManualOrder = file.Order!, Notes = file.Items, TrashedNotes = file.Trash, Groups = file.Groups! };

    internal override NoteDocument Starter() => new()
    {
        Title = LocalizationService.GetString("FirstNoteTitle"), Content = LocalizationService.GetString("FirstNoteContent")
    };

    internal override bool Mend(IReadOnlyCollection<NoteDocument> documents) => NoteHierarchy.Repair(documents);

    /// <summary>Pictures and other files, those of earlier versions too.</summary>
    internal override IReadOnlyList<string> FilesNamedBy(IEnumerable<NoteDocument> documents) => [.. documents
        .SelectMany(note => ScribDocFiles.All(note).Select(file => file.DataFilePath)
            .Concat(note.Images.Concat((note.EditHistory ?? []).SelectMany(version => version.Images ?? [])).Select(image => image.DataFilePath)))
        .Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.OrdinalIgnoreCase)];

    // ---- Documents --------------------------------------------------------------------------------------

    private (string Font, double Size, double Indent, double Spacing)? _template;
    /// <summary>The settings a new note begins with, read again once they change.</summary>
    internal void ForgetTemplate() => _template = null;
    private (string Font, double Size, double Indent, double Spacing) Template
    {
        get
        {
            if (_template is { } known) return known;
            var settings = AppSettingsService.Load();
            return (_template = (string.IsNullOrWhiteSpace(settings.PreferredFontFamily) ? "Calibri" : settings.PreferredFontFamily, settings.StartingFontSize,
                settings.PreferredIndentSize > 0 ? settings.PreferredIndentSize : 48, settings.StartingLineSpacing)).Value;
        }
    }

    internal override NoteDocument New() => new()
    {
        Title = LocalizationService.GetString("NewNoteTitle"),
        FontFamily = Template.Font, FontSize = Template.Size, IndentSize = Template.Indent, LineSpacing = Template.Spacing
    };

    /// <summary>What a note from elsewhere may come without.</summary>
    internal void Complete(NoteDocument document)
    {
        if (string.IsNullOrWhiteSpace(document.FontFamily)) document.FontFamily = Template.Font;
        if (document.FontSize <= 0) document.FontSize = AppSettingsService.Load().PreferredFontSize;
        if (document.IndentSize is not > 0) document.IndentSize = Template.Indent;
    }

    internal override NoteCardViewModel CreateItem(NoteDocument document) => new(document);
    /// <summary>The texts are looked for in their index (<see cref="NotesLibrary"/>).</summary>
    internal override bool ContainsText(NoteDocument document, string query) => false;
    internal override NoteDocument Copy(NoteDocument source) => NoteBranchCopy.Copy([source])[0];

    protected override void PutContent(NoteDocument target, NoteDocument source)
    {
        foreach (var property in EditorHosting.ScalarProperties<NoteDocument>.Values) property.SetValue(target, property.GetValue(source));
        target.Text = source.Text;
    }

    /// <summary>A title stays as it was typed; a note may have none.</summary>
    internal override void Tidy(NoteDocument document)
    {
        if (document.Id == Guid.Empty) document.Id = Guid.NewGuid();
        document.Tags ??= [];
        // A reminder from before there could be several.
        if (document.Schedules is not { Count: > 0 } && document.ScheduledAt is { } at)
            document.Schedules = [new NoteScheduleEntry { ScheduledAt = at, Note = document.ScheduleNote ?? string.Empty }];
        document.Schedules = ScheduleEntries.Normalize(document.Schedules);
    }
}
