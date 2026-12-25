using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

public partial class MainWindow
{
    public AppUpdateCoordinator? Updates { get; private set; }
    private MainViewModel? _updateViewModel;

    internal void InitializeUpdateNotifications(AppUpdateCoordinator? updates)
    {
        if (updates is null) return;
        Updates = updates;
        Updates.PropertyChanged += UpdateStateChanged;
        LocalizationService.CultureChanged += UpdateCultureChanged;
        Loaded += (_, _) => RefreshUpdateNotifications();
        DataContextChanged += UpdateDataContextChanged;
        Closed += (_, _) =>
        {
            if (_updateViewModel is not null) _updateViewModel.PropertyChanged -= UpdateDashboardChanged;
            Updates.PropertyChanged -= UpdateStateChanged;
            LocalizationService.CultureChanged -= UpdateCultureChanged;
            Updates.Dispose();
        };
        ObserveUpdateDashboard();
        RefreshUpdateNotifications();
    }

    private void ObserveUpdateDashboard()
    {
        if (_updateViewModel is not null) _updateViewModel.PropertyChanged -= UpdateDashboardChanged;
        _updateViewModel = DataContext as MainViewModel;
        if (_updateViewModel is not null) _updateViewModel.PropertyChanged += UpdateDashboardChanged;
    }

    private void UpdateDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        ObserveUpdateDashboard();
        RefreshUpdateNotifications();
    }

    private void UpdateDashboardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsActiveDashboardReady) or nameof(MainViewModel.ActiveDashboard)
            or nameof(MainViewModel.IsActiveDashboardLoadFailed))
            RefreshUpdateNotifications();
    }

    private void UpdateStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppUpdateCoordinator.HasPendingNotice)) RefreshUpdateNotifications();
    }

    private void Bell_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReminderBell.DoNotDisturb)) RefreshUpdateNotifications();
    }

    private void UpdateCultureChanged(object? sender, EventArgs e) => RefreshUpdateNotifications();
    private void ViewUpdate_Click(object sender, RoutedEventArgs e) => ShowAvailableUpdateDetails();

    private void RefreshUpdateNotifications()
    {
        if (Updates is not { } updates) return;
        SettingsUpdateBadge.Visibility = updates.HasAvailableUpdate ? Visibility.Visible : Visibility.Collapsed;
        var label = updates.HasAvailableUpdate
            ? string.Format(LocalizationService.GetString("SettingsUpdateAvailableFormat"), updates.AvailableVersion)
            : LocalizationService.GetString("Settings");
        SidebarSettingsButton.ToolTip = label;
        AutomationProperties.SetName(SidebarSettingsButton, label);
        // Its words stay while it fades out.
        if (updates.HasPendingNotice)
        {
            UpdateWord.Text = string.Format(LocalizationService.GetString("UpdateChipFormat"), updates.AvailableVersion);
            UpdateButton.ToolTip = string.Format(LocalizationService.GetString("UpdateAvailableVersionFormat"), updates.AvailableVersion);
        }
        UpdateNotice.SetShown(updates.HasPendingNotice && _updateViewModel?.Bell.DoNotDisturb != true);
        BellButton.ShowUpdate(updates.HasPendingNotice ? UpdateWord.Text : null, updates.LastResult?.LatestRelease?.PublishedAt);

        if (IsLoaded && _updateViewModel is { } vm
            && ((vm.IsActiveDashboardReady && !IsLoadingDashboardActive) || vm.IsActiveDashboardLoadFailed))
            _ = updates.StartAfterDashboardReadyAsync();
    }

    internal void ShowAvailableUpdateDetails()
    {
        if (Updates?.LastResult is not { IsUpdateAvailable: true } result) return;
        new UpdateCheckDialog(result) { Owner = this }.ShowDialog();
    }
}
