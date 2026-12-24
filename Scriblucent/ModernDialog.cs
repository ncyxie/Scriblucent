using Scriblucent.Localization;
using Scriblucent.Views;
using System.Windows;

namespace Scriblucent;

public enum ModernDialogTone
{
    Info,
    Question,
    Warning,
    /// <summary>The main answer takes something away.</summary>
    Danger,
    Error
}

public enum ModernDialogResult
{
    Cancel,
    Primary,
    Secondary
}

/// <summary>Words that need an answer, or need to be read. The main answer says what it does and is
/// Enter's, except for one that takes something away or warns: there Enter calls it off.</summary>
public static class ModernDialog
{
    public static ModernDialogResult Show(
        Window? owner,
        string title,
        string message,
        ModernDialogTone tone,
        string primaryText,
        string? cancelText = null,
        string? secondaryText = null)
    {
        var dialog = new ModernMessageDialog(title, message, tone, primaryText, cancelText, secondaryText);
        var resolvedOwner = owner ?? ResolveOwner();
        // A Window can only own another Window once it has been shown - assigning an unshown
        // owner (e.g. a hosted editor whose content is already detached) throws, so guard it.
        if (resolvedOwner is { IsVisible: true })
            dialog.Owner = resolvedOwner;

        dialog.ShowDialog();
        ActivateOwner(resolvedOwner);
        return dialog.SelectedChoice;
    }

    private static void ActivateOwner(Window? owner)
    {
        var target = owner is { IsVisible: true } ? owner : Application.Current?.MainWindow;
        if (target is null)
            return;

        try
        {
            target.Activate();
        }
        catch
        {
            // Owner may be closing; ignore.
        }
    }

    public static void ShowInfo(Window? owner, string title, string message)
    {
        Show(owner, title, message, ModernDialogTone.Info, LocalizationService.GetString("Ok"));
    }

    public static void ShowError(Window? owner, string title, string message)
    {
        Show(owner, title, message, ModernDialogTone.Error, LocalizationService.GetString("Ok"));
    }

    public static bool ConfirmDanger(
        Window? owner,
        string title,
        string message,
        string primaryText,
        string? cancelText = null)
    {
        return Show(
            owner,
            title,
            message,
            ModernDialogTone.Danger,
            primaryText,
            cancelText ?? LocalizationService.GetString("Cancel")) == ModernDialogResult.Primary;
    }

    public static bool ConfirmWarning(
        Window? owner,
        string title,
        string message,
        string primaryText,
        string? cancelText = null)
    {
        return Show(
            owner,
            title,
            message,
            ModernDialogTone.Warning,
            primaryText,
            cancelText ?? LocalizationService.GetString("Cancel")) == ModernDialogResult.Primary;
    }

    private static Window? ResolveOwner()
    {
        if (Application.Current?.Windows is not { } windows)
            return null;

        foreach (Window window in windows)
        {
            if (window.IsActive && window.IsVisible)
                return window;
        }

        return Application.Current.MainWindow?.IsVisible == true
            ? Application.Current.MainWindow
            : null;
    }
}
