using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Scriblucent.Services.AI;

/// <summary>Which language a text is in, asked from Windows itself (Extended Linguistic Services).</summary>
internal static class TextLanguage
{
    private static readonly Guid Detection = new("CF7E00B1-909B-4d95-A8F4-611F7C377702");

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumOptions { public nint Size, Category, InputLanguage, OutputLanguage, InputScript, OutputScript, InputContentType, OutputContentType, Guid; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bag { public nint Size, Ranges; public uint RangesCount; public nint ServiceData; public uint ServiceDataSize; public nint CallerData; public uint CallerDataSize; public nint Context; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Range { public uint Start, End; public nint Description; public uint DescriptionLength; public nint Data; public uint DataSize; public nint ContentType, ActionIds; public uint ActionsCount; public nint ActionNames; }

    [DllImport("elscore.dll")] private static extern int MappingGetServices(ref EnumOptions options, out nint services, out uint count);
    [DllImport("elscore.dll")] private static extern int MappingFreeServices(nint services);
    [DllImport("elscore.dll", CharSet = CharSet.Unicode)] private static extern int MappingRecognizeText(nint service, string text, uint length, uint index, nint options, ref Bag bag);
    [DllImport("elscore.dll")] private static extern int MappingFreePropertyBag(ref Bag bag);

    /// <summary>Best guesses first, such as "lt", "en"; none when Windows cannot tell.</summary>
    public static IReadOnlyList<string> Of(string text)
    {
        var id = Marshal.AllocHGlobal(16);
        nint services = 0;
        try
        {
            Marshal.StructureToPtr(Detection, id, false);
            var options = new EnumOptions { Size = Marshal.SizeOf<EnumOptions>(), Guid = id };
            if (MappingGetServices(ref options, out services, out var count) != 0 || count == 0) return [];
            var bag = new Bag { Size = Marshal.SizeOf<Bag>() };
            if (MappingRecognizeText(services, text, (uint)text.Length, 0, 0, ref bag) != 0) return [];
            string[] names = [];
            if (bag.RangesCount > 0)
            {
                var range = Marshal.PtrToStructure<Range>(bag.Ranges);
                names = Marshal.PtrToStringUni(range.Data, (int)range.DataSize / 2).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            }
            MappingFreePropertyBag(ref bag);
            return names;
        }
        catch (DllNotFoundException) { return []; }
        finally
        {
            if (services != 0) MappingFreeServices(services);
            Marshal.FreeHGlobal(id);
        }
    }

    /// <summary>Two texts of one thing, such as a card and an answer to it, in different languages. A word or two is
    /// often too little to tell; then they pass for one language.</summary>
    /// <param name="around">Tells the first one's language where it is too short itself.</param>
    public static bool Differ(string one, string around, string other)
    {
        static string[] Told(string text) => [.. Of(text).Select(name => name.Split('-')[0])];
        return Told(other) is { Length: > 0 } others && (Told(one) is { Length: > 0 } own ? own : Told(around)) is [var first, ..] && !others.Contains(first);
    }

    /// <summary>The note's language. Sentences and long lines tell it; word lists and formulas do not.</summary>
    public static CultureInfo? Of(StudyNote note)
    {
        var lines = note.Sections.Where(s => StudyNote.Pairs(s) is null).SelectMany(s => s.Body.Split('\n')).ToList();
        var text = string.Join("\n", lines);
        if (text.Trim().Length < 40) text = note.Title + "\n" + note.Whole;
        // A short text can be taken for another language; one that cannot even write its letters
        // (English and "ą") is out. A bare word list is in two languages: either one will do.
        return Of(text).Select(CultureInfo.GetCultureInfo).FirstOrDefault(culture => lines.Count == 0 || CanWrite(culture, text));
    }

    /// <summary>Its English name, as the prompts are in English.</summary>
    public static string? EnglishName(CultureInfo? culture) => culture?.EnglishName.Split('(')[0].Trim();

    private static bool CanWrite(CultureInfo culture, string text)
    {
        var letters = text.Normalize().Where(char.IsLetter).ToArray();
        var page = culture.TextInfo.ANSICodePage;
        if (page == 0 || letters.Length == 0) return true; // languages without a set of their own: Windows' word
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var set = Encoding.GetEncoding(page, new EncoderReplacementFallback("\0"), DecoderFallback.ReplacementFallback);
        return set.GetBytes(letters).Count(b => b == 0) <= letters.Length * .02; // a foreign name or two is fine
    }
}
