using System.Windows.Controls;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>Keep choices as names so the dropdown can recycle its visible rows.</summary>
internal sealed class FontFamilyChoices(ComboBox box)
{
    internal static readonly string[] Preferred =
    [
        "Calibri", "Aptos", "Segoe UI", "Arial", "Times New Roman", "Verdana", "Tahoma",
        "Georgia", "Trebuchet MS", "Cambria", "Garamond", "Consolas", "Courier New"
    ];

    // Enumerate the OS fonts only on demand. Settings can warm this cache in the background.
    private static readonly Lazy<string[]> InstalledNames = new(() => Fonts.SystemFontFamilies
        .Select(family => family.Source)
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase).ToArray(), LazyThreadSafetyMode.PublicationOnly);

    internal static IReadOnlyList<string> Installed => InstalledNames.Value;
    internal static IEnumerable<string> ForNotes => Installed.Order(StringComparer.CurrentCultureIgnoreCase);

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(IEnumerable<string> names)
    {
        foreach (var name in names)
            if (_names.Add(name)) box.Items.Add(name);
    }

    // A document can name a font before discovery finishes, or one missing on this machine.
    internal void Select(string name)
    {
        if (!_names.TryGetValue(name, out var item))
        {
            _names.Add(name);
            box.Items.Add(name);
            item = name;
        }
        if (box.SelectedItem as string != item) box.SelectedItem = item;
    }
}
