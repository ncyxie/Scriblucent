using System.Text.Json.Nodes;
using System.Windows;
using Scriblucent.Models;

namespace Scriblucent.Controls;

/// <summary>The notes a document can be linked to. Asked for only when needed: an editor that opens
/// does not take a list of the whole library with it.</summary>
/// <param name="Title">A note's title; null when it is not there.</param>
/// <param name="Open">Opens a note, to be written in at a place when one is given.</param>
/// <param name="Choose">Asks for a note, the linked one left out; null when none was chosen.</param>
/// <param name="Markdown">A note's text as AI reads it, as it is now; null when it is not there.</param>
/// <param name="Stand">When a note was last changed (no time at all while it is being written in), and its text as AI reads it; null when it is not there.</param>
/// <param name="Page">A note's page as it is now, to be shown; null when it can not be.</param>
public sealed record NoteLinks(Func<Guid, string?> Title, Action<Guid, JsonObject?> Open, Func<Window, Guid?, Guid?> Choose, Func<Guid, string?> Markdown, Func<Guid, (DateTime At, Func<Task<string?>> Text)?> Stand, Func<Guid, NoteToShow?> Page);

/// <param name="Note">Its fonts and spacing.</param>
public sealed record NoteToShow(NoteDocument Note, JsonObject Content);
