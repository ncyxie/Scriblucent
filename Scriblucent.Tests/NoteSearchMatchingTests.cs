using System.Reflection;
using System.Windows.Threading;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

[Collection("Layout reveal")]
public class NoteSearchMatchingTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void Matching_parts_separately_equals_matching_the_space_joined_search_text() => Sta(() =>
    {
        var vm = new MainViewModel(new AppSettings { EnableAutoSave = false, EnableAiFeatures = false }, false, false);
        var groupId = Guid.NewGuid();
        var metadata = (Dictionary<Guid, NoteGroupData>)typeof(MainViewModel).GetField("_groupMetadata", Flags)!.GetValue(vm)!;
        metadata[groupId] = new NoteGroupData { GroupId = groupId, Name = "Biology Exam" };
        var notes = new[]
        {
            new NoteDocument { Title = "Cell membranes", Content = "Lipid bilayer", Tags = ["science", "cells"], GroupId = groupId },
            new NoteDocument { Title = "Shopping", Content = "Milk, eggs", Tags = ["home"] },
            new NoteDocument { Title = "Exam plan", Content = "", Tags = [] , GroupId = groupId },
        }.Select(document => new NoteCardViewModel(document, _ => { })).ToArray();

        var queries = new[]
        {
            "cell", "CELL membranes", "biology", "Biology Exam", "exam", "milk,eggs", "milk;home", "science|cells",
            "  spaced   out  ", "nomatch", "membranes nomatch", LocalizationService.GetString("Groups"),
            LocalizationService.GetString("UngroupedNotes"), "ungrouped shopping", "bio exam cell", ",;|",
        };

        foreach (var query in queries)
        foreach (var note in notes)
        {
            typeof(MainViewModel).GetField("_searchQuery", Flags)!.SetValue(vm, query);
            var actual = (bool)typeof(MainViewModel).GetMethod("MatchesSearch", Flags)!.Invoke(vm, [note])!;
            Assert.True(Reference(vm, note, query) == actual, $"'{query}' vs '{note.Title}' changed: now {actual}");
        }
    });

    // The pre-optimization formula: split the query, join haystack, group name and group state
    // with spaces, and require every token in the joined text.
    private static bool Reference(MainViewModel vm, NoteCardViewModel note, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var tokens = query.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return true;
        // The words inside the note come from the search index, which this model has none of.
        var haystack = (string)typeof(MainViewModel).GetMethod("BuildSearchHaystack", Flags)!.Invoke(vm, [note])!;
        var groupName = (string)typeof(MainViewModel).GetMethod("GetNoteGroupName", Flags)!.Invoke(vm, [note])!;
        var groupState = note.Document.GroupId.HasValue ? LocalizationService.GetString("Groups") : LocalizationService.GetString("UngroupedNotes");
        var searchable = string.Join(' ', haystack, groupName, groupState);
        return tokens.All(token => searchable.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { action(); } catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
