using System.ComponentModel;
using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Jettison.Core.Sys;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

public sealed record AreaItem(string Tag, string Name, string Description, string Glyph, string Found, string Selected);

public sealed record DriveItem(string Name, string Free, double PercentUsed, bool IsLow);

public sealed partial class HomePage : Page
{
    private readonly CleanSession _session = App.Current.Session;

    public HomePage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _session.Changed += Show;
        _session.PropertyChanged += OnProgress;
        App.Current.Updates.Changed += ShowUpdate;
        Show();
        ShowUpdate();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _session.Changed -= Show;
        _session.PropertyChanged -= OnProgress;
        App.Current.Updates.Changed -= ShowUpdate;
    }

    private void ShowUpdate()
    {
        var updates = App.Current.Updates;
        if (updates.Available is { } version) UpdateInfo.Title = $"Jettison {version} is available";
        UpdateInfo.IsOpen = updates.ShowOnHome;
    }

    private void OnUpdateInfoClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) App.Current.Updates.Dismiss();
    }

    private async void OnShowUpdate(object sender, RoutedEventArgs e) => await App.Current.Updates.CheckAndShowAsync();

    private void Show()
    {
        bool busy = _session.IsBusy;
        IdleCard.Visibility = Ui.VisibleIf(!busy);
        BusyCard.Visibility = Ui.VisibleIf(busy);
        AdminInfo.IsOpen = !CleanSession.IsElevated && !busy;
        var result = _session.Result;
        Summary.Text = _session.State switch
        {
            SessionState.Scanning => "Looking for files, folders and registry entries that can go.",
            SessionState.Cleaning => "Removing what you selected.",
            SessionState.Ready when result is not null => $"Last scan: {Ui.When(result.Finished)}.",
            _ => "Find out what can be cleaned. A scan only looks and removes nothing.",
        };

        if (busy)
        {
            BusyTitle.Text = _session.State == SessionState.Scanning ? "Scanning" : "Cleaning";
            ShowProgress();
        }
        else if (result is null)
        {
            IdleGlyph.Glyph = "";
            IdleTitle.Text = "Ready to scan";
            IdleText.Text = "Temporary files, caches, old logs, leftovers of removed programs and dead registry entries.";
            ScanButton.Content = "Scan";
            ScanButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            CleanButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            var ready = result.Selected.Where(f => _session.WaitsFor(f) is null).ToList();
            var waiting = result.Selected.Where(f => _session.WaitsFor(f) is not null).ToList();
            int entries = ready.OfType<RegistryFinding>().Count();
            int files = ready.Where(f => f is not RegistryFinding).Sum(f => Math.Max(1, f.Count));
            string kind = ready.Any(f => f is DockerFinding) ? "item" : "file";
            bool cleaned = _session.LastReport is { Cancelled: false };
            string wait = waiting.Count == 0 ? ""
                : $"{Format.Bytes(waiting.Sum(f => f.Size))} more can be cleaned when you close {ProgramNames.Join(waiting.Select(f => _session.WaitsFor(f)!))}.";

            IdleGlyph.Glyph = ready.Count > 0 ? "" : "";
            IdleTitle.Text = ready.Count > 0 ? (files > 0 ? $"{(ready.Sum(f => f.Size) is > 0 and var size ? Format.Bytes(size) : Format.Count(files, "item"))} can be cleaned" : $"{Format.Count(entries, "registry entry", "registry entries")} can be cleaned")
                : cleaned ? "All clean" : "Nothing to clean now";
            string chosen = (files, entries) switch
            {
                (0, 0) => waiting.Count > 0 ? "" : cleaned ? "Everything you selected is done." : "Look at the items below to select something.",
                (_, 0) => $"{Format.Count(files, kind)} selected.",
                (0, _) => "",
                _ => $"{Format.Count(files, kind)} and {Format.Count(entries, "registry entry", "registry entries")} selected.",
            };
            IdleText.Text = string.Join(" ", new[] { chosen, wait }.Where(t => t.Length > 0));
            ScanButton.Content = "Scan again";
            ScanButton.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
            CleanButton.Visibility = Visibility.Visible;
            CleanButton.IsEnabled = ready.Count > 0;
        }

        ShowReport();
        AreasPanel.Visibility = Ui.VisibleIf(result is not null && !busy);
        if (result is not null)
            Areas.ItemsSource = new[]
            {
                Area("files", CleanArea.Files, "Junk files", "Temporary files, caches, logs, Docker and the Recycle Bin", ""),
                Area("leftovers", CleanArea.Leftovers, "Leftovers", "Folders and shortcuts of programs that are gone", ""),
                Area("registry", CleanArea.Registry, "Registry", "Entries that point to files that do not exist", ""),
            };
        Drives.ItemsSource = LoadDrives();

        AreaItem Area(string tag, CleanArea area, string name, string description, string glyph)
        {
            var found = result.In(area).ToList();
            int chosen = found.Count(f => f.Selected);
            string size = area == CleanArea.Registry ? "" : $" · {Format.Bytes(found.Sum(f => f.Size))}";
            return new AreaItem(tag, name, description, glyph,
                found.Count == 0 ? "Nothing found" : Format.Count(found.Count, "item") + size,
                found.Count == 0 ? "" : chosen == 0 ? "none selected" : $"{chosen:N0} selected");
        }
    }

    private void ShowReport()
    {
        ReportInfo.IsOpen = _session.LastReport is not null && !_session.IsBusy;
        if (_session.LastReport is not { } report) return;
        ReportInfo.Severity = report.Cancelled ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        ReportInfo.Title = report.Cancelled ? "Cleaning was cancelled" : "Cleaning finished";
        ReportInfo.Message = $"{Format.Count(report.Removed, "item")} removed, {Format.Bytes(report.BytesFreed)} freed."
            + (report.Skipped > 0 ? $" {Format.Count(report.Skipped, "item")} stayed, mostly because Windows or a program is using them. That is normal; the log has the details." : "")
            + (report.BackupFolder is not null ? " You can restore from Backups." : "")
            + DockerText(report)
            + (report.Done.Any(f => f is RegistryFinding) ? " Windows can keep using some removed registry entries until you restart." : "");
    }

    private static string DockerText(CleanReport report) =>
        report.DockerDiskFreed is > 0 and var smaller ? $" The disk file of Docker is {Format.Bytes(smaller)} smaller."
        : report.DockerDiskFreed is 0 ? " The disk file of Docker did not get smaller: no free space is marked in it. If you removed something in Docker, clean “Docker disk file” once while Docker Desktop runs, and once more after you quit it."
        : report.DockerDiskMarked ? " To give the free space in Docker back to Windows, quit Docker Desktop and then clean “Docker disk file”."
        : report.DockerDiskProblem is { } problem ? $" The disk file of Docker did not get smaller: {problem}." : "";

    private void OnProgress(object? sender, PropertyChangedEventArgs e)
    {
        if (_session.IsBusy) ShowProgress();
    }

    private void ShowProgress()
    {
        bool scanning = _session.State == SessionState.Scanning;
        BusyBar.Value = _session.Percent;
        BusyText.Text = (_session.Bytes > 0 ? $"{Format.Bytes(_session.Bytes)} {(scanning ? "found" : "freed")} · " : "") + _session.Activity;
    }

    private static List<DriveItem> LoadDrives()
    {
        if (Program.DemoDirectory is not null)
            return [new("Windows (C:)", "41.8 GB free of 476 GB", 91.2, true), new("Data (D:)", "620 GB free of 931 GB", 33.4, false)];
        var items = new List<DriveItem>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!LocalDisk.Is(drive) || drive.TotalSize == 0) continue;
                double used = 100.0 * (drive.TotalSize - drive.TotalFreeSpace) / drive.TotalSize;
                string label = drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : "Local disk";
                items.Add(new DriveItem($"{label} ({drive.Name.TrimEnd('\\')})", $"{Format.Bytes(drive.TotalFreeSpace)} free of {Format.Bytes(drive.TotalSize)}", used, used > 90));
            }
            catch (IOException) { }   // just disconnected
            catch (UnauthorizedAccessException) { }
        }
        return items;
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await _session.ScanAsync();

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        if (_session.Result is { } result) await _session.CleanAsync(result.Selected.ToList());
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _session.Cancel();

    private void OnOpenArea(object sender, RoutedEventArgs e) => App.Current.MainWindow!.Navigate((string)((Button)sender).Tag);

    private void OnViewLog(object sender, RoutedEventArgs e)
    {
        if (_session.LastReport?.LogFile is { } log) Ui.OpenTextFile(log);
    }

    private void OnRestartAsAdministrator(object sender, RoutedEventArgs e)
    {
        if (Program.RelaunchElevated()) App.Current.MainWindow!.Close();
    }
}
