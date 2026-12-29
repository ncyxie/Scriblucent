using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>A map that AI makes: a branch at a time, each under the last, in the order of the note.</summary>
public partial class MindMapPreviewWindow : IStudySetEditor
{
    StudyKind IStudySetEditor.Makes => StudyKind.Map;
    AiLine IStudySetEditor.Line => Bar.Ai;
    NewsLine IStudySetEditor.News => Bar.News;
    UndoNotice IStudySetEditor.Undone => Undone;
    bool IStudySetEditor.IsEmpty => _root.Children.Count == 0;
    string IStudySetEditor.CountText => LocalizationService.Count("MindMapBranchCountFormat", _root.Children.Count);

    void IStudySetEditor.MadeWith(AiModel model)
    {
        _modelDisplayName = model.FullName;
        ShowAiMade();
    }

    void IStudySetEditor.AddMade(IReadOnlyList<StudyItem> items) => throw new NotSupportedException();

    void IStudySetEditor.AddMade(MapBranch branch)
    {
        InitializeWorkspaceMap();
        var made = new MindMapNode
        {
            Text = branch.Name,
            Children = [.. branch.Ideas.Select(idea => new MindMapNode { Text = idea.Text, Children = [.. idea.Details.Select(detail => new MindMapNode { Text = detail })] })]
        };
        // Not something the person did: undoing their last change must not take it away.
        foreach (var earlier in _undoStack.Concat(_redoStack)) Join(earlier, CloneNode(made, preserveId: true));
        Join(_root, made);
        RebuildMap(animate: MapCanvas.IsVisible, moveNodes: true, grows: true);
    }

    /// <summary>A branch that is there already may still get more.</summary>
    private static void Join(MindMapNode root, MindMapNode branch)
    {
        if (root.Children.Find(child => child.Text == branch.Text) is { } there) there.Children.AddRange(branch.Children);
        else root.Children.Add(branch);
    }

    Action IStudySetEditor.PutAway()
    {
        var old = _root.Children.ToList();
        void Hold(IEnumerable<MindMapNode> branches)
        {
            _undoStack.Clear(); _redoStack.Clear();
            UpdateUndoRedoButtonStates();
            ClearSelectedNodes();
            _root.Children.Clear(); _root.Children.AddRange(branches);
            RebuildMap();
        }
        Hold([]);
        return () => Hold(old);
    }

    void IStudySetEditor.ShowComing(bool coming) { }

    void IStudySetEditor.ShowAnswers(bool shown) => ShowTopLine();

    private void ShowTopLine() => TopLine.Visibility = Bar.HasLine ? Visibility.Visible : Visibility.Collapsed;
}
