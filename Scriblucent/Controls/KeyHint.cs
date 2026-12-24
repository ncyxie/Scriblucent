using System.Windows;
using System.Windows.Controls;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

/// <summary>A key of the keyboard, drawn as one, in a line that tells what it does.</summary>
public sealed class KeyHint : Border
{
    public KeyHint(string key)
    {
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(5);
        Padding = new Thickness(6, 1, 6, 1);
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(BorderBrushProperty, "BorderColor");
        Child = Word(key, FontWeights.SemiBold);
    }

    /// <summary>Keys, and the names of the words between them.</summary>
    internal static void Fill(StackPanel line, params object[] parts)
    {
        foreach (var part in parts)
        {
            if (line.Children.Count > 0 && part is FrameworkElement key) key.Margin = new Thickness(5, 0, 0, 0);
            line.Children.Add(part as UIElement ?? Word(LocalizationService.GetString((string)part), FontWeights.Normal, 5));
        }
    }

    private static TextBlock Word(string text, FontWeight weight, double before = 0)
    {
        var word = new TextBlock { Text = text, FontWeight = weight, Margin = new Thickness(before, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        word.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
        word.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
        return word;
    }
}
