using CommunityToolkit.Mvvm.ComponentModel;
using Jettison.App.Helpers;
using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Microsoft.UI.Xaml.Controls;

namespace Jettison.App.Services;

/// <summary>
/// Looks for large files or duplicates in a folder, and moves what the user picks to the Recycle Bin. Apart from the
/// scan for clutter: it takes longer, and these are the user's own files. Goes on when the user opens another page.
/// </summary>
public abstract partial class DiskTool(App app) : ObservableObject
{
    private CancellationTokenSource? _cancel;

    [ObservableProperty] public partial bool IsBusy { get; private set; }
    [ObservableProperty] public partial string Activity { get; private set; } = "";

    /// <summary>-1 while it is not known.</summary>
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial long Bytes { get; private set; }

    /// <summary>The folder that was looked in.</summary>
    public string? Folder { get; private set; }
    public HashSet<DiskFile> Selected { get; } = [];

    /// <summary>There is another result, or the work started or stopped.</summary>
    public event Action? Changed;

    protected abstract void Find(DiskExplorer explorer, string folder, IProgress<ScanProgress> progress, CancellationToken ct);
    protected abstract void Forget(IReadOnlyCollection<DiskFile> gone);
    protected virtual IReadOnlyList<DuplicateGroup>? Groups => null;

    public void Cancel() => _cancel?.Cancel();

    public Task ScanAsync(string folder) => RunAsync("The folder could not be scanned", async ct =>
    {
        var explorer = new DiskExplorer(app.Session.CreateContext());
        var progress = new Progress<ScanProgress>(p => (Activity, Percent, Bytes) = (p.Activity, p.Fraction < 0 ? -1 : p.Fraction * 100, p.BytesFound));
        await Task.Run(() => Find(explorer, folder, progress, ct), ct);
        Folder = folder;
        Selected.Clear();
    });

    public async Task MoveSelectedAsync()
    {
        var files = Selected.ToList();
        if (IsBusy || files.Count == 0) return;
        string amount = $"{Format.Count(files.Count, "file")}, {Format.Bytes(files.Sum(f => f.Size))}";
        string copies = Groups is null ? "" : "\n\nAt least one copy of each file is always kept.";
        if (!await Ui.ConfirmAsync("Move to the Recycle Bin?",
                $"{amount}.\n\nYou can restore them from the Recycle Bin. The space is freed when you empty it.{copies}", "Move")) return;
        await RunAsync("The files could not be moved", async ct =>
        {
            nint window = WinRT.Interop.WindowNative.GetWindowHandle(app.MainWindow);
            var progress = new Progress<CleanProgress>(p => (Activity, Percent, Bytes) = (p.Activity, p.Fraction * 100, p.BytesFreed));
            var report = await new FileMover(app.Session.CreateContext(), app.Data).MoveAsync(files, Groups, window, progress, ct);
            Forget(report.Moved);
            Selected.ExceptWith(report.Moved);
            string kept = report.Kept == 0 ? "" : $" {Format.Count(report.Kept, "file")} {(report.Kept == 1 ? "was" : "were")} not moved. See the log in Activity for details.";
            app.MainWindow?.ShowInfo(report.Kept > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, "",
                $"{Format.Count(report.Moved.Count, "file")} ({Format.Bytes(report.Size)}) moved to the Recycle Bin. Empty it to free up the space.{kept}");
        });
    }

    private async Task RunAsync(string problem, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        (Activity, Percent, Bytes) = ("", -1, 0);
        using var cancel = _cancel = new CancellationTokenSource();
        IsBusy = true;
        Changed?.Invoke();
        try { await work(cancel.Token); }
        catch (OperationCanceledException) { }   // the previous result stays
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { app.MainWindow?.ShowError(problem, ex.Message); }
        finally
        {
            _cancel = null;
            IsBusy = false;
            Changed?.Invoke();
        }
    }
}

public sealed partial class LargeFilesTool(App app) : DiskTool(app)
{
    public DiskUsage? Result { get; private set; }

    protected override void Find(DiskExplorer explorer, string folder, IProgress<ScanProgress> progress, CancellationToken ct) =>
        Result = explorer.FindLarge(folder, progress, ct);

    protected override void Forget(IReadOnlyCollection<DiskFile> gone) => Result?.Remove(gone);
}

public sealed partial class DuplicatesTool(App app) : DiskTool(app)
{
    public List<DuplicateGroup>? Result { get; private set; }
    protected override IReadOnlyList<DuplicateGroup>? Groups => Result;

    protected override void Find(DiskExplorer explorer, string folder, IProgress<ScanProgress> progress, CancellationToken ct) =>
        Result = explorer.FindDuplicates(folder, progress, ct);

    protected override void Forget(IReadOnlyCollection<DiskFile> gone)
    {
        var set = gone.ToHashSet();
        Result = Result?.Select(g => g with { Files = g.Files.Where(f => !set.Contains(f)).ToList() }).Where(g => g.Files.Count > 1).ToList();
    }
}
