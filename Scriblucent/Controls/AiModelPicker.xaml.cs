using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>The models to choose from, by what they are good at. In the settings each can be downloaded and
/// deleted here too.</summary>
public partial class AiModelPicker : ItemsControl
{
    public static readonly DependencyProperty ShowsFilesProperty = DependencyProperty.Register(nameof(ShowsFiles), typeof(bool), typeof(AiModelPicker), new(false));
    public bool ShowsFiles { get => (bool)GetValue(ShowsFilesProperty); set => SetValue(ShowsFilesProperty, value); }

    private readonly Row[] _rows;

    public AiModelPicker()
    {
        InitializeComponent();
        ItemsSource = _rows = [.. AiModel.All.Select(model => new Row(this, model))];
        // A download goes on while the settings are closed.
        Loaded += (_, _) => { Download.Changed += Tell; LocalizationService.CultureChanged += OnCulture; Tell(); };
        Unloaded += (_, _) => { Download.Changed -= Tell; LocalizationService.CultureChanged -= OnCulture; };
    }

    /// <summary>The person chose another.</summary>
    public event Action? Chosen;

    internal AiModel Picked
    {
        get => _rows.First(row => row.IsPicked).Model;
        set { foreach (var row in _rows) row.IsPicked = row.Model == value; }
    }

    private void OnCulture(object? sender, EventArgs e) => Tell();
    internal void Tell() { foreach (var row in _rows) row.Tell(); }

    private void Picked_Checked(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Row { IsPicked: false } row) return;
        Picked = row.Model;
        Chosen?.Invoke();
    }

    private async void Files_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var model = ((Row)((FrameworkElement)sender).DataContext).Model;
        var window = Window.GetWindow(this);
        if (Download.Model == model) { Download.Stop(); return; }
        if (AiModelFiles.IsHere(model))
        {
            if (!ModernDialog.ConfirmDanger(window, Text("AiToolsDeleteTitle"), string.Format(Text("AiToolsDeletePromptFormat"), Text(model.NameKey)), Text("Delete"))) return;
            try { AiModelFiles.Delete(model); }
            catch (System.IO.IOException) { ModernDialog.ShowInfo(window, Text("AiToolsDeleteTitle"), Text("AiModelInUse")); }
            Tell();
            return;
        }
        if (Download.Model is not null) return;
        try { await Download.RunAsync(model); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ModernDialog.ShowError(window, Text("Error"), StudyRun.Explain(ex)); }
    }

    private static string Text(string key) => LocalizationService.GetString(key);

    /// <summary>The one download started from the settings.</summary>
    private static class Download
    {
        private static CancellationTokenSource? _stop;
        internal static AiModel? Model { get; private set; }
        internal static int? Percent { get; private set; }
        internal static event Action? Changed;

        internal static async Task RunAsync(AiModel model)
        {
            using var stop = _stop = new CancellationTokenSource();
            (Model, Percent) = (model, 0);
            Changed?.Invoke();
            try { await AiModelFiles.EnsureAsync(model, new Progress<AiDownload>(step => { if (Model != model) return; Percent = step.Percent; Changed?.Invoke(); }), stop.Token); }
            finally { (Model, _stop) = (null, null); Changed?.Invoke(); }
        }

        internal static void Stop() => _stop?.Cancel();
    }

    private sealed class Row(AiModelPicker picker, AiModel model) : ViewModelBase
    {
        private bool _isPicked;
        public AiModel Model => model;
        public bool IsPicked { get => _isPicked; set => SetProperty(ref _isPicked, value); }
        public string Name => Text(model.NameKey);
        public bool RunsWell => model.RunsWell(AiComputer.Here);
        /// <summary>What is already downloaded is theirs to use.</summary>
        public bool IsOffered => model.Runs(AiComputer.Here) || AiModelFiles.IsHere(model);
        public string Note => string.Join(" ", new[]
        {
            picker.ShowsFiles ? model.FullName + "." : "",
            Text(model.TextKey) + ".",
            RunsWell ? "" : Text(model.Runs(AiComputer.Here) ? "AiModelSlowHere" : "AiModelTooWeakHere")
        }.Where(part => part != ""));
        public string Size => Download.Model != model ? string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:0.0} GB", model.Size / 1e9)
            : Download.Percent is { } percent ? $"{percent} %" : Text("AiModelChecking");
        public string Action => Text(Download.Model == model ? "Cancel" : AiModelFiles.IsHere(model) ? "Delete" : "Download");
        internal void Tell() => OnPropertyChanged(string.Empty);
    }
}
