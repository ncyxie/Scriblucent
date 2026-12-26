using System.Windows;

namespace Scriblucent.Controls;

/// <summary>The notes a document can be linked to. Asked for only when needed: an editor that opens
/// does not take a list of the whole library with it.</summary>
/// <param name="Title">A note's title; null when it is not there.</param>
/// <param name="Open">Opens a note.</param>
/// <param name="Choose">Asks for a note, the linked one left out; null when none was chosen.</param>
/// <param name="Markdown">A note's text as AI reads it, as it is now; null when it is not there.</param>
public sealed record NoteLinks(Func<Guid, string?> Title, Action<Guid> Open, Func<Window, Guid?, Guid?> Choose, Func<Guid, string?> Markdown);
