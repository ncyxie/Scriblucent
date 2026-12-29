using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent.Controls;

internal abstract class QuizTakingItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Changed(name);
    }
    protected void Changed(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One answer to choose while a quiz is taken.</summary>
internal sealed class QuizTakingOption(QuizOption option, int index, bool isSquare) : QuizTakingItem
{
    public QuizOption Option { get; } = option;
    public string Letter { get; } = QuizOptionMarker.LetterFromIndex(index);
    public bool IsSquare { get; } = isSquare;
    public bool IsSelected { get; set { Set(ref field, value); Changed(nameof(Mark)); } }
    /// <summary>The question is answered for good, and its right answer shows.</summary>
    public bool IsChecked { get; set { if (field == value) return; field = value; Changed(string.Empty); } }
    // Where several hold, one without a tick was not chosen.
    public QuizOptionState Mark => !IsChecked ? IsSelected ? QuizOptionState.Chosen : QuizOptionState.None
        : Option.IsCorrect ? IsSelected || !IsSquare ? QuizOptionState.Right : QuizOptionState.None
        : IsSelected ? QuizOptionState.Wrong : QuizOptionState.None;
    // The row is drawn like the editor's.
    public bool IsCorrectAfterSubmit => IsChecked && Option.IsCorrect;
    public bool IsIncorrectSelectedAfterSubmit => IsChecked && IsSelected && !Option.IsCorrect;
}

internal enum QuizNumberState { None, Answered, Right, Partly, Wrong }

/// <summary>A question's number at the side.</summary>
internal sealed class QuizNavItem(int index) : QuizTakingItem
{
    public int Index { get; } = index;
    public string Number => (Index + 1).ToString(CultureInfo.CurrentCulture);
    public QuizNumberState State { get; set => Set(ref field, value); }
    public bool IsCurrent { get; set => Set(ref field, value); }
    public bool IsFlagged { get; set => Set(ref field, value); }
    public bool CanJump { get; set => Set(ref field, value); } = true;
    public string? NavToolTip { get; set => Set(ref field, value); }
}

/// <summary>The questions of a finished quiz that ended alike.</summary>
internal sealed class QuizResultSection(AnswerMark mark, string title) : QuizTakingItem
{
    public AnswerMark Mark { get; } = mark;
    public string Title { get; } = title;
    public IReadOnlyList<QuizResultItem> Rows { get; set => Set(ref field, value); } = [];
    public bool IsOpen { get; set => Set(ref field, value); } = true;
}

/// <summary>An answer after the quiz, in its results and in the history.</summary>
internal sealed record QuizResultItem : CardRow
{
    /// <summary>What its buttons ask of the page it stands on.</summary>
    public static readonly RoutedUICommand CountAsRight = new(), CountAsWrong = new(), ShowInNote = new();

    public QuizResultItem(AttemptAnswer answer, int index)
    {
        Index = index;
        (Mark, IsOwnWords, IsByAi) = (answer.Mark, answer.IsOwnWords, answer.IsByAi);
        HeaderText = $"{index + 1}. {answer.Question}";
        UserAnswerText = answer.Given ?? LocalizationService.GetString("QuizNoAnswer");
        CorrectAnswerText = IsCorrect && !IsOwnWords ? "" : answer.Right ?? "";
        Explanation = IsCorrect ? "" : answer.Explanation ?? "";
    }

    public int Index { get; }
    /// <summary>The same row, also when it is made anew; another one where its mark changed.</summary>
    public object Id => (Mark, Index);
    public AnswerMark Mark { get; }
    public bool IsCorrect => Mark == AnswerMark.Right;
    /// <summary>Typed, and not word for word the saved answer: the person has the last word on it.</summary>
    public bool IsOwnWords { get; }
    /// <summary>The model decided it, and the person has not said otherwise.</summary>
    public bool IsByAi { get; }
    public string HeaderText { get; }
    public string UserAnswerText { get; }
    public string CorrectAnswerText { get; }
    public string Explanation { get; }
    public bool IsFlagged { get; init; }
    /// <summary>The quiz has a note to show its place in.</summary>
    public bool HasNote { get; set => Set(ref field, value); }
    /// <summary>The note beside the results shows this question's place.</summary>
    public bool IsInNote { get; set => Set(ref field, value); }
    public bool HasCorrectAnswer => CorrectAnswerText.Length > 0;
    public bool HasExplanation => Explanation.Length > 0;
}
