using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace Jettison.App.Services;

/// <summary>
/// After something was cleaned in Docker: waits until Docker does not use its disk file, and then makes it smaller. The user
/// does not have to do anything. When Jettison is closed before that, it goes on the next time it opens.
/// </summary>
public sealed class DockerWatcher(App app)
{
    private DispatcherQueueTimer? _timer;
    private bool _busy, _wasFree;

    /// <summary>Starts waiting, if there is something to wait for.</summary>
    public void Start()
    {
        if (!app.Settings.ShrinkDockerDisk || _timer is not null) return;
        _wasFree = false;
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(10);
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
    }

    private async Task CheckAsync()
    {
        if (_busy || app.Session.IsBusy) return;
        _busy = true;
        try
        {
            var context = app.Session.CreateContext();
            // Free twice in a row: Docker can be between stopping and starting.
            bool free = await Task.Run(() => context.DockerDesktop is not { } docker || docker.FindDisk(context) is not { } path || docker.IsFree(path));
            bool go = free && _wasFree;
            _wasFree = free;
            if (!go) return;

            var result = await Task.Run(() => new DockerShrinker(context, app.Data).TryShrink());
            if (result.State == ShrinkState.Waiting) return;
            _timer?.Stop();
            _timer = null;
            app.Settings.ShrinkDockerDisk = false;
            app.SaveSettings();
            if (result.State == ShrinkState.Done)
                app.MainWindow?.ShowInfo(InfoBarSeverity.Success, "", $"Docker cleanup finished: {Format.Bytes(result.Freed)} of disk space freed.");
            else if (result.State == ShrinkState.Failed)
                app.MainWindow?.ShowInfo(InfoBarSeverity.Warning, "Docker's disk file could not be shrunk", result.Problem ?? "");
            app.Session.NotifyChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write("Docker", ex); }   // try again at the next tick
        finally { _busy = false; }
    }
}
