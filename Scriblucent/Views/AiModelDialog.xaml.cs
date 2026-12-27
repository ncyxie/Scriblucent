using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>Before the first download: which model, the fitting one already picked. A computer too weak for any is told so.</summary>
public partial class AiModelDialog : DialogWindow
{
    private AiModelDialog(AiModel picked)
    {
        InitializeComponent();
        Models.Picked = picked;
        Models.Chosen += ShowWhatNext;
        ShowWhatNext();
    }

    /// <summary>The model to work with: at once when there is one, else the person chooses. Null when they would rather not.</summary>
    internal static AiModel? Choose(Window owner)
    {
        var chosen = AiModel.Find(AppSettingsService.Load().AiModelKey);
        var here = AiModel.All.Where(AiModelFiles.IsHere).ToList();
        if (chosen is not null && here.Contains(chosen)) return chosen;
        var suggested = AiModel.Suggested(AiComputer.Here);
        if (chosen is null && here.Count > 0) return here.Contains(suggested) ? suggested : here[0];
        var settings = AppSettingsService.Load();
        if (here.Count == 0 && !suggested.Runs(AiComputer.Here))
        {
            // Said once: Convert goes with the switch, and the settings can bring it back.
            settings.EnableAiFeatures = false;
            AppSettingsService.Save(settings);
            AiFeatureGate.NotifyChanged();
            ModernDialog.ShowInfo(owner, LocalizationService.GetString("AiTooWeakTitle"), string.Format(LocalizationService.GetString("AiTooWeakFormat"), suggested.Least >> 30));
            return null;
        }
        var dialog = new AiModelDialog(here.Count > 0 && chosen!.Runs(AiComputer.Here) ? chosen : suggested) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        settings = AppSettingsService.Load();
        settings.AiModelKey = dialog.Models.Picked.Key;
        AppSettingsService.Save(settings);
        return dialog.Models.Picked;
    }

    private void ShowWhatNext() => ContinueButton.Content = LocalizationService.GetString(AiModelFiles.IsHere(Models.Picked) ? "Continue" : "AiModelDownloadAndContinue");

    private void Continue_Click(object sender, RoutedEventArgs e) => Leave(true);
}
