using System.Windows;
using System.Windows.Controls;
using Scriblucent.Icons;
using Scriblucent.Models;

namespace Scriblucent.Controls;

/// <summary>What a typed answer is worth, as a small round mark.</summary>
internal sealed class AnswerMarkBadge : Border
{
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(
        nameof(Mark), typeof(AnswerMark), typeof(AnswerMarkBadge), new PropertyMetadata(AnswerMark.Wrong, (d, _) => ((AnswerMarkBadge)d).Show()));
    public AnswerMark Mark { get => (AnswerMark)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }

    private readonly AppIcon _icon = new() { Width = 12, Height = 12 };
    private readonly TextBlock _sign = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public AnswerMarkBadge()
    {
        Width = Height = 22;
        CornerRadius = new CornerRadius(11);
        _sign.SetResourceReference(TextBlock.FontSizeProperty, "Type.Meta");
        Show();
    }

    private void Show()
    {
        var (back, front) = Mark switch
        {
            AnswerMark.Right => ("AccentSuccessSubtle", "AccentSuccessSubtleForeground"),
            AnswerMark.Half => ("AccentWarningSubtle", "AccentWarningSubtleForeground"),
            AnswerMark.Wrong => ("AccentDangerSubtle", "AccentDangerSubtleForeground"),
            _ => ("AccentPrimarySubtleHover", "AccentPrimarySubtleForeground")
        };
        SetResourceReference(BackgroundProperty, back);
        if (Mark is AnswerMark.Right or AnswerMark.Wrong)
        {
            _icon.Kind = Mark == AnswerMark.Right ? AppIconKind.Checkmark : AppIconKind.Close;
            _icon.SetResourceReference(AppIcon.ForegroundProperty, front);
            Child = _icon;
            return;
        }
        _sign.Text = Mark switch { AnswerMark.Half => "\u00bd", AnswerMark.Waiting => "\u2026", _ => "?" };
        _sign.SetResourceReference(TextBlock.ForegroundProperty, front);
        Child = _sign;
    }
}
