using System.Reflection;
using System.Windows.Threading;
using Scriblucent.Library;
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
        var vm = new MainViewModel(new AppSettings { EnableAiFeatures = false }, false, false);
        var groupId = Guid.NewGuid();
        var groups = (Dictionary<Guid, LibraryGroupData>)typeof(NotesLibrary).GetField("_groupData", Flags)!.GetValue(vm.Notes)!;
        groups[groupId] = new LibraryGroupData { GroupId = groupId, Name = "Biology Exam" };
        var notes = new[]
        {
            new NoteDocument { Title = "Cell membranes", Content = "Lipid bilayer", Tags = ["science", "cells"], GroupId = groupId },
            new NoteDocument { Title = "Shopping", Content = "Milk, eggs", Tags = ["home"] },
            new NoteDocument { Title = "Exam plan", Content = "", Tags = [] , GroupId = groupId },
        }.Select(document => new NoteCardViewModel(document)).ToArray();

        var queries = new[]
        {
            "cell", "CELL membranes", "biology", "Biology Exam", "exam", "milk,eggs", "milk;home", "science|cells",
            "  spaced   out  ", "nomatch", "membranes nomatch", "bio exam cell", ",;|",
        };

        foreach (var query in queries)
        foreach (var note in notes)
        {
            vm.Notes.SearchQuery = query;
            var actual = (bool)typeof(NotesLibrary).GetMethod("Matches", Flags)!.Invoke(vm.Notes, [note])!;
            Assert.True(Reference(note, note.Document.GroupId is null ? "" : "Biology Exam", query) == actual, $"'{query}' vs '{note.Title}' changed: now {actual}");
        }
    });

    // As it was first written: the query's words, each somewhere in the title, tags, dates and group's name joined.
    private static bool Reference(NoteCardViewModel note, string groupName, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var tokens = query.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return true;
        // The words inside the note come from the search index, which this model has none of.
        var searchable = string.Join(' ', note.SearchText, groupName);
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
