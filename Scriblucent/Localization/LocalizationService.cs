using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Runtime.InteropServices;

namespace Scriblucent.Localization;

public sealed class LocalizationProvider : INotifyPropertyChanged
{
    public static LocalizationProvider Instance { get; } = new();

    private LocalizationProvider()
    {
    }

    private static readonly ResourceManager ResourceManager = new("Scriblucent.Resources.Strings", Assembly.GetExecutingAssembly());

    public string this[string key] => ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    internal static string? In(string key, string language) => ResourceManager.GetString(key, CultureInfo.GetCultureInfo(language));

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}

public static class LocalizationService
{
    public const string English = "en";
    public const string Lithuanian = "lt";
    public const string SystemLanguage = "System";

    public static event EventHandler? CultureChanged;

    public static string GetString(string key)
    {
        return LocalizationProvider.Instance[key];
    }

    /// <summary>Whether a text is this one of the app's own, in any of its languages.</summary>
    public static bool IsIn(string key, string text)
        => new[] { English, Lithuanian }.Any(language => string.Equals(LocalizationProvider.In(key, language), text, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>"1 card", "2 cards": a number with its word in the form it asks for. The resource holds
    /// the forms with | between them: one and many in English; in Lithuanian one (1, 21), a few (2-9,
    /// 22) and many (10-20, 30).</summary>
    public static string Count(string key, int number)
    {
        var forms = GetString(key).Split('|');
        var tens = number % 100 / 10;
        var ones = number % 10;
        var form = forms.Length == 3
            ? ones == 0 || tens == 1 ? 2 : ones == 1 ? 0 : 1
            : number == 1 ? 0 : forms.Length - 1;
        return string.Format(CultureInfo.CurrentCulture, forms[form], number);
    }

    /// <summary>A day and time as the whole app writes it: "24 Dec, 14:39", another year's with its year.</summary>
    public static string When(DateTime at)
    {
        if (at.Kind == DateTimeKind.Utc) at = at.ToLocalTime();
        return at.ToString(at.Year == DateTime.Today.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
    }

    /// <summary>A day alone, with its weekday: "Thu, 24 Dec", another year's with its year.</summary>
    public static string Day(DateTime day) =>
        day.ToString(day.Year == DateTime.Today.Year ? "ddd, d MMM" : "ddd, d MMM yyyy", CultureInfo.CurrentCulture);

    public static string FormatAiGeneratedTooltip(
        string generatedWithFormatKey,
        string modelDisplayName,
        bool includeReviewDisclaimer = true)
    {
        var generated = string.Format(GetString(generatedWithFormatKey), modelDisplayName.Trim());
        if (!includeReviewDisclaimer)
            return generated;

        return generated + Environment.NewLine + GetString("AiReviewDisclaimer");
    }

    public static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || string.Equals(language, SystemLanguage, StringComparison.OrdinalIgnoreCase))
            return SystemLanguage;

        return string.Equals(language, Lithuanian, StringComparison.OrdinalIgnoreCase)
            || language.StartsWith("lt-", StringComparison.OrdinalIgnoreCase)
            ? Lithuanian
            : English;
    }

    internal static string ResolveLanguage(string? language, CultureInfo systemUiCulture)
    {
        var preference = NormalizeLanguage(language);
        return preference == SystemLanguage
            ? (systemUiCulture.TwoLetterISOLanguageName == Lithuanian ? Lithuanian : English)
            : preference;
    }

    private static CultureInfo GetWindowsUiCulture()
    {
        // CurrentUICulture is changed by the app's explicit language choice, so it
        // cannot tell us which language Windows uses when switching back to System.
        try { return CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()); }
        catch (CultureNotFoundException) { return CultureInfo.InstalledUICulture; }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ushort GetUserDefaultUILanguage();

    public static void SetCulture(string? language)
    {
        var normalized = NormalizeLanguage(language);
        var culture = new CultureInfo(normalized == SystemLanguage
            ? ResolveLanguage(normalized, GetWindowsUiCulture()) : normalized);

        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        LocalizationProvider.Instance.Refresh();
        CultureChanged?.Invoke(null, EventArgs.Empty);
    }
}
