using Scriblucent.Library;
using Scriblucent.Services;
using Scriblucent.ViewModels;

/// <summary>Groups dashboard items the way a person does: chosen, then "Group selected".</summary>
internal static class DashboardGroups
{
    internal static void Make(MainViewModel vm, DashboardMotionScope scope, params Guid[] items)
    {
        vm.Front(scope.Kind());
        vm.Ready(scope.Kind());
        vm.DashboardSelection.Begin(items[0]);
        foreach (var item in items.Skip(1)) vm.DashboardSelection.Toggle(item);
        Assert.True(vm.GroupSelectedNotesCommand.CanExecute(null));
        vm.GroupSelectedNotesCommand.Execute(null);
        vm.DashboardSelection.End();
    }
}
