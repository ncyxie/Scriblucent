using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Scriblucent.Models;
using Scriblucent.Services.AI;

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
    public QuizOptionState Mark => IsSelected ? QuizOptionState.Chosen : QuizOptionState.None;
    // The row is drawn like the editor's, which also marks checked answers; here they are only told at the end.
    public bool IsCorrectAfterSubmit => false;
    public bool IsIncorrectSelectedAfterSubmit => false;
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

internal sealed record QuizResultItem : CardRow, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public required int Index { get; init; }
    /// <summary>The same row, also when it is made anew; another one where its mark changed.</summary>
    public object Id => (Mark, Index);
    public required AnswerMark Mark { get; init; }
    public bool IsCorrect => Mark == AnswerMark.Right;
    /// <summary>Typed, and not word for word the saved answer: the person has the last word on it.</summary>
    public bool IsOwnWords { get; init; }
    /// <summary>The model decided it, and the person has not said otherwise.</summary>
    public bool IsByAi { get; init; }
    public required string HeaderText { get; init; }
    public required string UserAnswerText { get; init; }
    public string CorrectAnswerText { get; init; } = "";
    public string Explanation { get; init; } = "";
    public bool IsFlagged { get; init; }
    /// <summary>The quiz has a note to show its place in.</summary>
    public bool HasNote
    {
        get;
        set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(nameof(HasNote))); }
    }
    /// <summary>The note beside the results shows this question's place.</summary>
    public bool IsInNote
    {
        get;
        set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(nameof(IsInNote))); }
    }
    public bool HasCorrectAnswer => CorrectAnswerText.Length > 0;
    public bool HasExplanation => Explanation.Length > 0;
}
