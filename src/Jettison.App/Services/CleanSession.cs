using CommunityToolkit.Mvvm.ComponentModel;
using Jettison.App.Helpers;
using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Jettison.Core.Sys;

namespace Jettison.App.Services;

public enum SessionState { NotScanned, Scanning, Ready, Cleaning }

/// <summary>The scan and its selection, shared by all pages, and the one place that starts a scan or a cleanup.</summary>
public sealed partial class CleanSession(App app) : ObservableObject
{
    private CancellationTokenSource? _cancel;

    [ObservableProperty] public partial SessionState State { get; private set; }
    [ObservableProperty] public partial string Activity { get; private set; } = "";
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial long Bytes { get; private set; }

    public ScanResult? Result { get; private set; }
    public CleanReport? LastReport { get; private set; }
    /// <summary>Running programs (process names) whose files were found. Those files wait until the program is closed.</summary>
    public HashSet<string> Running { get; private set; } = [];

    /// <summary>The running program that keeps this finding from being cleaned, or null.</summary>
    public string? WaitsFor(Finding f) => f is FileFinding file ? file.Processes.FirstOrDefault(Running.Contains) : null;

    /// <summary>Looks again which programs run, for example when the user comes back after closing one.</summary>
    public async Task RefreshRunningAsync()
    {
        if (Result is not { } result || IsBusy) return;
        var findings = result.All.ToList();
        var now = new HashSet<string>(await Task.Run(() => Cleaner.RunningPrograms(findings)), StringComparer.OrdinalIgnoreCase);
        if (now.SetEquals(Running) || IsBusy) return;
        Running = now;
        Changed?.Invoke();
    }

    public bool IsBusy => State is SessionState.Scanning or SessionState.Cleaning;

    /// <summary>The state or the selection changed.</summary>
    public event Action? Changed;

    public static bool IsElevated =>
#if DEBUG
        Program.DemoDirectory is not null ||
#endif
        CleanContext.ProcessIsElevated;

    internal CleanContext CreateContext() =>
#if DEBUG
        Program.DemoDirectory is { } demo ? DemoMode.Context(demo, app.Settings) :
#endif
        CleanContext.ForThisPc(app.Settings, new List<string> { app.Data.Folder, BackupStore.AdministratorFolder, AppContext.BaseDirectory });

    public static bool CanClean(Finding f) => IsElevated || !f.NeedsAdmin;

    public void NotifyChanged() => Changed?.Invoke();

    private void SetState(SessionState state)
    {
        State = state;
        Changed?.Invoke();
    }

    public void Cancel() => _cancel?.Cancel();

    public async Task ScanAsync()
    {
        if (IsBusy) return;
        var previous = Result;
        LastReport = null;
        (Activity, Percent, Bytes) = ("", 0, 0);
        SetState(SessionState.Scanning);
        using var cancel = _cancel = new CancellationTokenSource();
        try
        {
            var context = CreateContext();
            var progress = new Progress<ScanProgress>(p => (Activity, Percent, Bytes) = (p.Activity, Math.Max(Percent, p.Fraction * 100), Math.Max(Bytes, p.BytesFound)));
            Result = await Task.Run(() => new Scanner(context).ScanAsync(progress, cancel.Token));
            if (previous is not null) RememberKept(previous, Result);
            foreach (string problem in Result.Problems) CrashLog.Write("Scan", new InvalidOperationException(problem));
            if (Result.Problems.Count > 0)
                app.MainWindow?.ShowInfo(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning, "Part of the scan failed", string.Join("\n", Result.Problems));
        }
        catch (OperationCanceledException) { Result = previous; }
        finally
        {
            _cancel = null;
            SetState(Result is null ? SessionState.NotScanned : SessionState.Ready);
        }
        await RefreshRunningAsync();
    }

    /// <summary>What the last cleanup could not remove is found again by a new scan. Keep the reason, and do not select it again.</summary>
    private static void RememberKept(ScanResult previous, ScanResult result)
    {
        var kept = previous.All.OfType<FileFinding>().Where(f => f.Kept is not null).ToList();
        foreach (var finding in result.All.OfType<FileFinding>())
        {
            if (kept.Find(k => k.CategoryId == finding.CategoryId && k.Location == finding.Location) is not { } old) continue;
            var files = old.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!finding.Files.All(f => files.Contains(f.Path))) continue;   // there is something new to clean
            finding.Kept = old.Kept;
            finding.Selected = false;
        }
    }

    /// <summary>Asks for confirmation and removes the given findings. Progress and result are shown on Home.</summary>
    public async Task CleanAsync(IReadOnlyList<Finding> findings)
    {
        findings = findings.Where(CanClean).ToList();
        if (IsBusy || findings.Count == 0) return;
        var cleaner = new Cleaner(CreateContext(), app.Backups, app.Data);
        await RefreshRunningAsync();
        var waiting = findings.Where(f => WaitsFor(f) is not null).ToList();
        findings = findings.Except(waiting).ToList();
        if (findings.Count == 0)
        {
            await Ui.MessageAsync("Close these programs first", $"What you selected belongs to {ProgramNames.Join(waiting.Select(f => WaitsFor(f)!))}. Close it completely, also in the notification area, and try again.");
            return;
        }
        if (await ConfirmAsync(cleaner, findings, waiting) is not { } confirmed || IsBusy) return;
        findings = confirmed;

        (Activity, Percent, Bytes) = ("", 0, 0);
        SetState(SessionState.Cleaning);
        app.MainWindow?.Navigate("home");
        using var cancel = _cancel = new CancellationTokenSource();
        try
        {
            var progress = new Progress<CleanProgress>(p => (Activity, Percent, Bytes) = (p.Activity, p.Fraction * 100, p.BytesFreed));
            LastReport = await cleaner.CleanAsync(findings, progress, cancel.Token);
            Result?.Remove(LastReport.Done);
            // What could not be removed now will not go by trying again: show it, but do not select it.
            foreach (var (old, rest) in LastReport.Left)
            {
                rest.Selected = rest.Kept is null && old.Selected;
                Result?.Replace(old, rest);
            }
        }
        finally
        {
            _cancel = null;
            SetState(SessionState.Ready);
        }
        await RefreshRunningAsync();
    }

    /// <summary>What the user agreed to clean, or null. Can offer to make Docker's disk file smaller as well.</summary>
    private async Task<IReadOnlyList<Finding>?> ConfirmAsync(Cleaner cleaner, IReadOnlyList<Finding> findings, List<Finding> waiting)
    {
        var disk = findings.OfType<DockerFinding>().FirstOrDefault(d => d.Kind == DockerKind.Disk);
        // Without this, what Docker removes does not give Windows any space.
        var offer = disk is null && findings.Any(f => f is DockerFinding)
            ? Result?.In(DockerScanner.Disk.Id).OfType<DockerFinding>().FirstOrDefault() : null;
        var backedUp = findings.Where(cleaner.BacksUp).ToList();
        var lost = findings.Where(f => !cleaner.BacksUp(f) && f != disk).ToList();

        var lines = new List<string>();
        int files = findings.Where(f => f is not (RegistryFinding or DockerFinding)).Sum(f => Math.Max(1, f.Count));
        int entries = findings.OfType<RegistryFinding>().Count(), docker = findings.OfType<DockerFinding>().Count(d => d != disk);
        if (files > 0) lines.Add($"{Format.Count(files, "file")}, {Format.Bytes(findings.Where(f => f is not DockerFinding).Sum(f => f.Size))}");
        if (docker > 0) lines.Add($"{Format.Count(docker, "Docker item")}, {Format.Bytes(findings.OfType<DockerFinding>().Sum(f => f.Size))}");
        if (entries > 0) lines.Add(Format.Count(entries, "registry entry", "registry entries"));
        string text = lines.Count == 0 ? "" : string.Join("\n", lines) + "\n\n";
        if (disk is not null) text += $"The disk file of Docker is made as small as possible. {Restarts(disk)}\n\n";

        if (backedUp.Count > 0) text += $"Backed up first, so you can restore it: {Names(backedUp)}.\n\n";
        if (lost.Count > 0) text += $"Removed for good, without a backup: {Names(lost)}.\n\n";
        if (waiting.Count > 0) text += $"Not now, because the program is open: {ProgramNames.Join(waiting.Select(f => WaitsFor(f)!))} ({Format.Bytes(waiting.Sum(f => f.Size))}).\n\n";
        text += "Files that are in use or changed since the scan are always kept.";
        bool destructive = lost.Any(f => f is RecycleBinFinding or DockerFinding);
        if (offer is null) return await Ui.ConfirmAsync("Clean the selected items?", text, "Clean", destructive) ? findings : null;

        var (agreed, also) = await Ui.ConfirmAsync("Clean the selected items?", text, "Clean", destructive,
            $"Also give the space back to Windows, by making the disk file of Docker smaller. {Restarts(offer)}", offer.RunningContainers == 0);
        return !agreed ? null : also ? findings.Append(offer).ToList() : findings;

        static string Restarts(DockerFinding d) => "If Docker Desktop is running, it stops for this and starts again"
            + (d.RunningContainers == 0 ? "." : $". {Format.Count(d.RunningContainers, "running container")} will stop, and may not start again by itself.");

        static string Names(IEnumerable<Finding> f)
        {
            var names = f.Select(x => Scanner.Category(x.CategoryId).Name).Distinct().ToList();
            return names.Count <= 6 ? string.Join(", ", names) : string.Join(", ", names.Take(5)) + $" and {names.Count - 5} more";
        }
    }
}
