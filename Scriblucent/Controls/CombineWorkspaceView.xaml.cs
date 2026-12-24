using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

public interface ICombineWorkspaceHost
{
    CombineWorkspacePresentation Workspace { get; }
}

public partial class CombineWorkspaceView : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

    private CombineWorkspacePresentation? _workspace;
    public CombineWorkspaceView()
    {
        InitializeComponent();
        Loaded += (_, _) => ObserveWorkspace();
        Unloaded += (_, _) => StopObserving();
        DataContextChanged += (_, _) => { if (IsLoaded) ObserveWorkspace(); };
    }
    private void ObserveWorkspace()
    {
        StopObserving();
        _workspace = (DataContext as ICombineWorkspaceHost)?.Workspace;
        if (_workspace is not null) _workspace.PropertyChanged += WorkspaceChanged;
    }
    private void StopObserving()
    {
        if (_workspace is not null) _workspace.PropertyChanged -= WorkspaceChanged;
        _workspace = null;
        SurfaceMotion.Stop(ResultSummary);
    }
    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CombineWorkspacePresentation.HasSelection) && _workspace?.HasSelection == true)
            SurfaceMotion.Arrive(ResultSummary, 220);
    }
    private void TagFilter_Click(object sender, RoutedEventArgs e)
    {
        TagFilterItemViewModel[] tags = [.. _workspace?.Tags.Cast<TagFilterItemViewModel>() ?? []];
        MoreMenu.OpenTags((Button)sender, tags, "CombineNoTags", () => { foreach (var tag in tags) tag.IsSelected = false; });
    }
    private void SourceRow_Click(object sender, RoutedEventArgs e) => _workspace?.ToggleSourceCommand.Execute(((FrameworkElement)sender).DataContext);
}
