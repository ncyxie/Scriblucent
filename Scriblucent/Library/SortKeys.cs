using Scriblucent.Localization;

namespace Scriblucent.Library;

/// <summary>The orders a dashboard can be in, as the settings keep them, and their names. The two
/// that count something (cards, questions, nodes) are each library's own.</summary>
internal static class SortKeys
{
    internal const string SortManual = "manual";
    internal const string SortLastModifiedDesc = "last-modified-desc";
    internal const string SortLastModifiedAsc = "last-modified-asc";
    internal const string SortCreatedAtDesc = "created-at-desc";
    internal const string SortCreatedAtAsc = "created-at-asc";
    internal const string SortTitleAsc = "title-asc";
    internal const string SortTitleDesc = "title-desc";

    /// <summary>In the order the menus list them, each with the resource of its name.</summary>
    internal static readonly (string Key, string Name)[] All =
    [
        (SortManual, "SortManual"),
        (SortLastModifiedDesc, "SortByLastModifiedDesc"), (SortLastModifiedAsc, "SortByLastModifiedAsc"),
        (SortCreatedAtDesc, "SortByCreatedAtDesc"), (SortCreatedAtAsc, "SortByCreatedAtAsc"),
        (SortTitleAsc, "SortByTitleAsc"), (SortTitleDesc, "SortByTitleDesc")
    ];

    internal static string NormalizeSortOptionKey(string? value) => Known(All, value);

    /// <summary>The key as listed, whatever its case; the latest first when it is none of them.</summary>
    internal static string Known(IEnumerable<(string Key, string Name)> sorts, string? value)
        => sorts.FirstOrDefault(sort => string.Equals(sort.Key, value, StringComparison.OrdinalIgnoreCase)).Key ?? SortLastModifiedDesc;

    internal static string GetSortOptionDisplayName(string key) => DisplayName(All, key);

    internal static string DisplayName(IEnumerable<(string Key, string Name)> sorts, string key)
    {
        var known = Known(sorts, key);
        return LocalizationService.GetString(sorts.First(sort => sort.Key == known).Name);
    }
}
