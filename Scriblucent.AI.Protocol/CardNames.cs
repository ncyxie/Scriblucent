namespace Scriblucent.AI.Protocol;

/// <summary>What the app and the worker both call the graphics cards.</summary>
public static class CardNames
{
    /// <summary>Two cards of one kind get a number each, in the order they come in.</summary>
    public static IReadOnlyList<string> Of(IReadOnlyList<string> names) =>
        [.. names.Select((name, i) => names.Count(x => x == name) == 1 ? name : $"{name} ({names.Take(i + 1).Count(x => x == name)})")];
}
