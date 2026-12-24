using System.Windows;
using System.Windows.Controls;
using Scriblucent.Icons;

namespace Scriblucent.Controls;

public enum QuizOptionState { None, Chosen, Right, Wrong }

/// <summary>The letter before an answer. Where one answer holds it is round, where several do it is
/// square; chosen, right and wrong ones show a mark in place of the letter.</summary>
public sealed class QuizOptionMark : Border
{
    public static readonly DependencyProperty LetterProperty = DependencyProperty.Register(
        nameof(Letter), typeof(string), typeof(QuizOptionMark), new PropertyMetadata("", (d, e) => ((QuizOptionMark)d)._letter.Text = (string)e.NewValue));
    public string Letter { get => (string)GetValue(LetterProperty); set => SetValue(LetterProperty, value); }

    public static readonly DependencyProperty IsSquareProperty = DependencyProperty.Register(
        nameof(IsSquare), typeof(bool), typeof(QuizOptionMark), new PropertyMetadata(false, (d, _) => ((QuizOptionMark)d).Show()));
    public bool IsSquare { get => (bool)GetValue(IsSquareProperty); set => SetValue(IsSquareProperty, value); }

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(QuizOptionState), typeof(QuizOptionMark), new PropertyMetadata(QuizOptionState.None, (d, _) => ((QuizOptionMark)d).Show()));
    public QuizOptionState State { get => (QuizOptionState)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    private readonly TextBlock _letter = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly AppIcon _mark = new() { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public QuizOptionMark()
    {
        Width = Height = 26;
        VerticalAlignment = VerticalAlignment.Center;
        _letter.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
        _letter.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
        Show();
    }

    private void Show()
    {
        CornerRadius = new CornerRadius(IsSquare ? 7 : 13);
        var colour = State switch { QuizOptionState.Chosen => "AccentPrimary", QuizOptionState.Right => "AccentSuccess", QuizOptionState.Wrong => "AccentDanger", _ => null };
        SetResourceReference(BackgroundProperty, colour ?? "InputSurface");
        if (colour is null) { Child = _letter; return; }
        _mark.Kind = State == QuizOptionState.Wrong ? AppIconKind.Close : AppIconKind.Checkmark;
        _mark.SetResourceReference(AppIcon.ForegroundProperty, colour + "Foreground");
        Child = _mark;
    }
}
