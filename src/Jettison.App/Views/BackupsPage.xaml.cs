using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Cleaning;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

public sealed class BackupView(Backup backup)
{
    public Backup Backup { get; } = backup;
    public bool CanRestore => Backup.CanRestore;
    public string Title => Ui.When(Backup.Manifest.Created);
    public string Detail => $"{Format.Count(Backup.Manifest.Items.Count, "item")} · {Format.Bytes(Backup.SizeOnDisk)} on disk"
        + (Backup.Manifest.Restored is { } r ? $" · restored {Ui.When(r)}" : "")
        + (CanRestore ? "" : " · made without administrator rights: start Jettison normally to restore it");
    public List<BackupItemView> Items { get; } = [.. backup.Manifest.Items.Select(i => new BackupItemView(backup, i))];
}

public sealed class BackupItemView(Backup backup, BackupItem item)
{
    public Backup Backup { get; } = backup;
    public BackupItem Item { get; } = item;
    public bool CanRestore => Backup.CanRestore;
    public string Title => $"{Scanner.Categories.FirstOrDefault(c => c.Id == Item.CategoryId)?.Name ?? "Other"}: {Item.Title}";
    public string Location => Item.Location;
    public string Amount => Item.IsRegistry ? "Registry" : $"{Format.Count(Item.Count, "file")} · {Format.Bytes(Item.Size)}";
}

public sealed partial class BackupsPage : Page
{
    private static readonly SemaphoreSlim Restoring = new(1, 1);

    public BackupsPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        var backups = await Task.Run(App.Current.Backups.List);
        List.ItemsSource = backups.Select(b => new BackupView(b)).ToList();
        Empty.Visibility = Ui.VisibleIf(backups.Count == 0);
        Summary.Text = backups.Count == 0 ? "What was removed, and can be put back."
            : $"{Format.Bytes(backups.Sum(b => b.SizeOnDisk))} in {Format.Count(backups.Count, "backup")}. Backups are deleted after {Format.Count(App.Current.Settings.KeepBackupsDays, "day")}.";
    }

    private async void OnRestoreAll(object sender, RoutedEventArgs e)
    {
        var view = (BackupView)((Button)sender).Tag;
        if (await Ui.ConfirmAsync("Restore this backup?",
                $"{Format.Count(view.Items.Count, "item")} removed on {view.Backup.Manifest.Created:g} will be put back where they were. Files that exist again are kept as they are.", "Restore"))
            await RestoreAsync(view.Backup, view.Backup.Manifest.Items);
    }

    private async void OnRestoreItem(object sender, RoutedEventArgs e)
    {
        var view = (BackupItemView)((HyperlinkButton)sender).Tag;
        await RestoreAsync(view.Backup, [view.Item]);
    }

    private async Task RestoreAsync(Backup backup, List<BackupItem> items)
    {
        if (App.Current.Session.IsBusy || !await Restoring.WaitAsync(0)) return;
        List.IsEnabled = false;
        Busy.Visibility = Visibility.Visible;
        var started = DateTime.Now;
        try
        {
            var report = await App.Current.Backups.RestoreAsync(backup, items, null, CancellationToken.None);
            App.Current.Data.AddHistory(new RunRecord(started, DateTime.Now, "restore", report.Restored, report.Kept + report.Problems.Count, 0, false, null));
            string kept = report.Kept > 0 ? $" {Format.Count(report.Kept, "file")} existed already and stayed as it is." : "";
            if (items.Any(i => i.IsRegistry)) kept += " Some registry entries only work again after you restart Windows.";
            if (report.Problems.Count == 0)
                App.Current.MainWindow!.ShowInfo(InfoBarSeverity.Success, "Restored", $"{Format.Count(report.Restored, "item")} put back.{kept}");
            else
            {
                CrashLog.Write("Restore", new IOException(string.Join("\n", report.Problems)));
                await Ui.MessageAsync("Not everything could be restored", $"{Format.Count(report.Restored, "item")} put back.{kept}\n\n{string.Join("\n", report.Problems.Take(30))}");
            }
        }
        finally
        {
            Restoring.Release();
            Busy.Visibility = Visibility.Collapsed;
            List.IsEnabled = true;
            await LoadAsync();
        }
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var view = (BackupView)((Button)sender).Tag;
        if (!await Ui.ConfirmAsync("Delete this backup?", $"The backup of {view.Backup.Manifest.Created:g} ({Format.Bytes(view.Backup.SizeOnDisk)}) is deleted. What is in it can no longer be restored.", "Delete", destructive: true)) return;
        try { await Task.Run(() => App.Current.Backups.Delete(view.Backup)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Current.MainWindow!.ShowError("The backup could not be deleted", ex.Message); }
        await LoadAsync();
    }
}
