using Scriblucent.Models;

namespace Scriblucent.Services;

internal static class CaptionFormatter
{
    internal static string Number(int number, CaptionNumbering numbering) => numbering switch
    {
        CaptionNumbering.Arabic => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        CaptionNumbering.RomanUpper => ToRoman(number),
        CaptionNumbering.RomanLower => ToRoman(number).ToLowerInvariant(),
        CaptionNumbering.LettersUpper => ToLetters(number, upper: true),
        CaptionNumbering.LettersLower => ToLetters(number, upper: false),
        _ => string.Empty
    };

    private static string ToRoman(int number)
    {
        if (number <= 0 || number >= 4000)
            return number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        int[] values = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
        string[] numerals = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            while (number >= values[i])
            {
                number -= values[i];
                sb.Append(numerals[i]);
            }
        }

        return sb.ToString();
    }

    private static string ToLetters(int number, bool upper)
    {
        if (number <= 0)
            return number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var sb = new System.Text.StringBuilder();
        while (number > 0)
        {
            number--;
            sb.Insert(0, (char)('A' + (number % 26)));
            number /= 26;
        }

        var text = sb.ToString();
        return upper ? text : text.ToLowerInvariant();
    }

}
