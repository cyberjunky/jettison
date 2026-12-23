using Jettison.App.Helpers;
using Jettison.Core.Cleaning;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

public sealed class RunItem(RunRecord run)
{
    public RunRecord Run { get; } = run;
    private bool IsMove => Run.Kind == FileMover.Kind;
    private bool IsRestore => Run.Kind == "restore";
    private bool IsDocker => Run.Kind == DockerShrinker.Kind;
    public string Title => IsDocker ? $"Freed {Format.Bytes(Run.BytesFreed)} from Docker" : IsMove ? $"Moved {Format.Bytes(Run.BytesFreed)} to the Recycle Bin" : IsRestore ? $"Restored {Format.Count(Run.Removed, "item")}"
        : Run.Cancelled ? $"Cancelled after {Format.Bytes(Run.BytesFreed)}" : $"Cleaned {Format.Bytes(Run.BytesFreed)}";
    public string Detail => IsDocker ? (Run.Skipped > 0 ? "Disk file could not be shrunk" : "Disk file shrunk") : (IsRestore ? "From a backup" : $"{Format.Count(Run.Removed, "item")} {(IsMove ? "moved" : "removed")}") + (Run.Skipped > 0 ? $" · {Run.Skipped:N0} kept" : "");
    public string When => Ui.When(Run.Started);
    public string Duration => (Run.Finished - Run.Started) is var t && t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))} s";
    public string Glyph => IsRestore ? "" : Run.Cancelled ? "" : "";
    public Brush Brush => Ui.Res(Run.Cancelled ? "TextFillColorSecondaryBrush" : "SystemFillColorSuccessBrush");
}

public sealed partial class ActivityPage : Page
{
    public ActivityPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        var runs = await Task.Run(App.Current.Data.LoadHistory);
        Runs.ItemsSource = runs.Select(r => new RunItem(r)).ToList();
        Empty.Visibility = Ui.VisibleIf(runs.Count == 0);
        ClearButton.IsEnabled = runs.Count > 0;
        Summary.Text = runs.Count == 0 ? "Every cleanup and restore." : $"{Format.Bytes(runs.Where(r => r.Kind != FileMover.Kind).Sum(r => r.BytesFreed))} cleaned in total. Click a cleanup to see its log.";
    }

    private void OnRunClicked(object sender, ItemClickEventArgs e)
    {
        if (((RunItem)e.ClickedItem).Run.LogFile is { } log) Ui.OpenTextFile(log);
    }

    private async void OnClear(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync("Clear the activity?", "The list and the logs are deleted. Backups stay.", "Clear", destructive: true)) return;
        try { App.Current.Data.ClearHistory(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Current.MainWindow!.ShowError("The activity could not be cleared", ex.Message); }
        await LoadAsync();
    }

    private void OnOpenLogsFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(App.Current.Data.LogsFolder);
        Ui.ShowInExplorer(App.Current.Data.LogsFolder);
    }
}
