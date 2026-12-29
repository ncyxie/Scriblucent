using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services.AI;

namespace Scriblucent.Controls;

/// <summary>What was found in the note for cards or a quiz, in place of their list until all of it is looked
/// through: what no longer fits with what the note says now, then what is new.</summary>
internal sealed class ReviewList : Grid
{
    private readonly List<(ReviewItem Item, Button Note)> _notes = [];
    private readonly PinnedEdge _foot;
    private readonly ScrollViewer? _under;

    /// <param name="foot">What stays above the list it stands in for ends in this.</param>
    /// <param name="showInNote">Null when the note is not there any more.</param>
    internal ReviewList(Review review, PinnedEdge foot, Action<ReviewItem>? showInNote)
    {
        (_foot, _under) = (foot, foot.List);
        var rows = new StackPanel { MaxWidth = 760, Margin = new Thickness(24, 10, 24, 48) };
        void Part(string heading, IEnumerable<ReviewItem> items)
        {
            var first = true;
            foreach (var item in items)
            {
                if (first)
                {
                    var title = new TextBlock { Text = Text(heading), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 14, 0, 10) };
                    title.SetResourceReference(TextBlock.FontSizeProperty, "Type.SectionTitle");
                    title.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
                    AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
                    rows.Children.Add(title);
                }
                first = false;
                rows.Children.Add(new RowCard { Content = Row(item, showInNote), Margin = new Thickness(0, 0, 0, 12) });
            }
        }
        Part("NewsNoLongerFits", review.Items.Where(item => item.Finding.Update!.Old is not null));
        Part("NewsNewInNote", review.Items.Where(item => item.Finding.Update!.Old is null));

        var list = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        list.SetResourceReference(StyleProperty, "RoundedContentScrollViewerStyle");
        Behaviors.RoundedClipBehavior.SetIsEnabled(list, false);
        list.Padding = new Thickness(0);
        Children.Add(list);
        foot.List = list;
    }

    /// <summary>Gives the place back to the set's own list.</summary>
    internal void Leave()
    {
        ((Panel)Parent).Children.Remove(this);
        _foot.List = _under;
    }

    private static string Text(string key) => LocalizationService.GetString(key);

    /// <summary>Tints the button of what the note beside the list shows.</summary>
    internal void ShowNoteOf(object? shown)
    {
        foreach (var (item, button) in _notes) EditorChromeContext.SetIsActive(button, ReferenceEquals(item, shown));
    }

    private DockPanel Row(ReviewItem item, Action<ReviewItem>? showInNote)
    {
        var update = item.Finding.Update!;
        var said = Said(update);
        var isOld = update.Old is not null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (showInNote is not null)
        {
            var note = new Button { Content = new AppIcon { Kind = AppIconKind.Notes, Width = 16, Height = 16 }, ToolTip = Text("ShowInNote"), Width = 32, Padding = new Thickness(0) };
            note.SetResourceReference(StyleProperty, "QuietWordButtonStyle");
            AutomationProperties.SetName(note, Text("ShowInNote"));
            note.Click += (_, _) => showInNote(item);
            _notes.Add((item, note));
            buttons.Children.Add(note);
        }
        buttons.Children.Add(Word(isOld ? "NewsUpdate" : "Add", () => item.Decide(true)));
        buttons.Children.Add(Word(isOld ? "NewsKeep" : "NewsSkip", () => item.Decide(false), quiet: true));

        var tagText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        tagText.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
        tagText.SetResourceReference(TextBlock.ForegroundProperty, "TagChipForeground");
        var tag = new SurfaceMaterialBorder { Child = tagText, Height = 22, Padding = new Thickness(9, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        SurfaceMaterial.SetKind(tag, SurfaceMaterialKind.Tinted);
        tag.SetResourceReference(Border.BackgroundProperty, "TagChipBackground");
        tag.SetResourceReference(Border.CornerRadiusProperty, "Radius.Chip");
        var decided = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        decided.Children.Add(tag);
        decided.Children.Add(Word("Undo", () => item.Decide(null), quiet: true));

        var right = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, -8, 0) };
        right.Children.Add(buttons); right.Children.Add(decided);
        decided.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(right, Dock.Right);
        var row = new DockPanel { Margin = new Thickness(0, 9, 0, 10) };
        row.Children.Add(right); row.Children.Add(said);

        item.PropertyChanged += (_, _) =>
        {
            var hadKeyboard = right.IsKeyboardFocusWithin;
            // Both keep their room, so that the text beside them does not break its lines anew.
            buttons.Visibility = item.IsTaken is null ? Visibility.Visible : Visibility.Hidden;
            decided.Visibility = item.IsTaken is null ? Visibility.Collapsed : Visibility.Visible;
            if (item.IsTaken is { } taken) tagText.Text = Text(taken ? isOld ? "NewsUpdated" : "NewsAdded" : isOld ? "NewsKept" : "NewsSkipped");
            UiMotion.Fade(said, item.IsTaken is null ? 1 : .6, UiMotion.OpenMs, UiMotion.OutQuad);
            if (hadKeyboard) (item.IsTaken is null ? buttons.Children[^2] : decided.Children[1]).Focus();
        };
        return row;
    }

    private static Button Word(string key, Action click, bool quiet = false)
    {
        var button = new Button { Content = Text(key) };
        button.SetResourceReference(StyleProperty, "QuietWordButtonStyle");
        if (quiet) button.SetResourceReference(Control.ForegroundProperty, "TextColorSecondary");
        button.Click += (_, _) => click();
        return button;
    }

    private static StackPanel Said(StudyUpdate update)
    {
        var (item, old) = (update.Item, update.Old?.Item);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        TextBlock Line(double above, string colour, params Inline[] parts)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, above, 0, 0) };
            line.SetResourceReference(TextBlock.FontSizeProperty, "Type.Body");
            line.SetResourceReference(TextBlock.ForegroundProperty, colour);
            line.Inlines.AddRange(parts);
            texts.Children.Add(line);
            return line;
        }
        Inline[] Swapped(string was, string now) => was == now ? [new Run(now)] : [Coloured(was, "AccentDangerSubtleForeground", struck: true), new Run("  "), Coloured(now, "AccentSuccessSubtleForeground")];

        Line(0, "TextColor", Swapped(old?.Question ?? item.Question, item.Question)).FontWeight = FontWeights.SemiBold;
        if (old is not null && old.Kind == item.Kind)
        {
            if (Answer(old) != Answer(item)) Line(4, "TextColorSecondary", Swapped(Answer(old), Answer(item)));
        }
        else if (item.Kind is "ONE" or "SEVERAL")
            Line(4, "TextColorSecondary", [.. item.Right.Concat(item.Wrong).Order(StringComparer.CurrentCultureIgnoreCase)
                .SelectMany(option => new Inline[] { new Run(" · "), item.Right.Contains(option) ? Coloured(option, "AccentSuccessSubtleForeground") : new Run(option) }).Skip(1)]);
        else if (old is not null) Line(4, "TextColorSecondary", Swapped(Answer(old), Answer(item)));
        else Line(4, "TextColorSecondary", new Run(Answer(item)));
        // A question's explanation: told when it is what changed, or when a statement is false and it says what is true.
        if (item.Kind != "" && item.Fact != "" && (old is not null ? old.Fact != item.Fact : item.Kind == "FALSE"))
            Line(4, "TextColorSecondary", Swapped(old?.Fact ?? item.Fact, item.Fact));
        return texts;
    }

    private static string Answer(StudyItem item) => item.Kind switch
    {
        "TRUE" => Text("QuizOptionTrue"),
        "FALSE" => Text("QuizOptionFalse"),
        "" => item.Answer,
        _ => string.Join(" · ", item.Right)
    };

    private static Run Coloured(string text, string colour, bool struck = false)
    {
        var run = new Run(text);
        run.SetResourceReference(TextElement.ForegroundProperty, colour);
        if (struck) run.TextDecorations = TextDecorations.Strikethrough; else run.FontWeight = FontWeights.SemiBold;
        return run;
    }
}
