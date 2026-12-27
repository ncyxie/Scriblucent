namespace Scriblucent.Models;

/// <summary>What the linked note said when a set was made from it, or was last looked through for what is new.
/// It stays in the person's own library: a set given away goes without it.</summary>
/// <param name="At">When the note had last been changed: while that is so nothing need be compared.</param>
/// <param name="Text">See <see cref="Services.AI.NoteRecord"/>.</param>
public sealed record NoteSeen(Guid Note, DateTime At, string Text);
