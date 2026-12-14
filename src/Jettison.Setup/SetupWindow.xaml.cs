using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Jettison.Setup;

/// <summary>One window: what will happen, how far it is, and one button for the next step.</summary>
public partial class SetupWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    private readonly bool _dark = UsesDarkMode();
    private readonly string _failure;
    private readonly Func<Task> _first;
    private Func<Task>? _next;
    private Release? _release;
    private bool _installing;

    public SetupWindow(bool uninstall)
    {
        InitializeComponent();
        ApplyColors();
        _failure = uninstall ? "Jettison could not be removed completely." : "Jettison could not be installed.";
        _first = uninstall ? AskUninstallAsync : CheckAsync;
        ShowStep("Jettison", "Disk and registry cleaner for Windows", null, null);
        Loaded += async (_, _) => await RunAsync(_first);
    }

    private void ShowStep(string heading, string body, string? action, Func<Task>? next, string close = "Cancel", string? details = null)
    {
        Heading.Text = heading;
        Body.Text = body;
        Details.Text = details ?? "";
        Details.Visibility = details is null ? Visibility.Collapsed : Visibility.Visible;
        ActionButton.Content = action;
        ActionButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        ActionButton.IsEnabled = true;
        CloseButton.Content = close;
        CloseButton.IsEnabled = true;
        _next = next;
        ProgressArea.Visibility = Visibility.Hidden;
        Progress.IsIndeterminate = false;
    }

    private void ShowProgress(string activity, int? percent)
    {
        Activity.Text = activity;
        Percent.Text = percent is { } p ? $"{p}%" : "";
        Progress.IsIndeterminate = percent is null;
        Progress.Value = percent ?? 0;
        ProgressArea.Visibility = Visibility.Visible;
    }

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (_next is { } step) await RunAsync(step);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private async Task RunAsync(Func<Task> step)
    {
        ActionButton.IsEnabled = false;
        try { await step(); }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_cts.IsCancellationRequested) return;
            ShowStep("That did not work", _failure, "Try again", _first, "Close",
                ex is SetupException ? ex.Message : ex.GetBaseException().Message);
        }
        finally { _installing = false; }
    }

    private async Task CheckAsync()
    {
        ShowStep("Jettison", "Disk and registry cleaner for Windows", null, null);
        ShowProgress("Looking up the latest version", null);
        _release = await Installer.FindLatestAsync(_cts.Token);
        var installed = await Task.Run(Installer.InstalledVersion);
        var latest = _release.Version;

        if (installed is not null && installed >= latest)
            ShowStep("Jettison is up to date", $"Version {installed} is installed on this computer.", "Start Jettison", StartAsync, "Close");
        else if (installed is not null)
            ShowStep($"Update Jettison to {latest}", $"Version {installed} is installed now. Your settings and backups are kept.\n\n" +
                "Jettison is closed if it is open.", "Update", InstallAsync);
        else
            ShowStep($"Install Jettison {latest}", "Finds temporary files, old logs, leftovers of removed programs and dead registry entries.\n\n" +
                "Setup downloads about 80 MB and installs Jettison for everyone who uses this computer.", "Install", InstallAsync);
    }

    private async Task InstallAsync()
    {
        ActionButton.IsEnabled = false;
        ShowProgress("Downloading", 0);
        int shown = 0;
        byte[] package = await Installer.DownloadAsync(_release!, p =>
        {
            if (Interlocked.Exchange(ref shown, p) == p) return;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_installing && !_cts.IsCancellationRequested) ShowProgress("Downloading", p);
            });
        }, _cts.Token);

        _installing = true;
        CloseButton.IsEnabled = false;   // Windows is changing the system now
        ShowProgress("Installing", null);
        await Task.Run(() => Installer.Install(package, _release!.Version));
        ShowStep("Jettison is installed", "You find it in Start. A scan only looks: nothing is removed until you choose Clean.", "Start Jettison", StartAsync, "Close");
    }

    private Task AskUninstallAsync()
    {
        ShowStep("Remove Jettison?", "The program is removed from this computer.", "Remove", UninstallAsync);
        RemoveData.Visibility = Visibility.Visible;
        return Task.CompletedTask;
    }

    private async Task UninstallAsync()
    {
        bool data = RemoveData.IsChecked == true;
        ActionButton.IsEnabled = false;
        RemoveData.Visibility = Visibility.Collapsed;
        _installing = true;
        CloseButton.IsEnabled = false;
        ShowProgress("Removing", null);
        await Task.Run(() => Installer.Uninstall(data));
        ShowStep("Jettison is removed", data ? "Your settings and backups are removed too." : "Your settings and backups are kept.", null, null, "Close");
    }

    private async Task StartAsync()
    {
        await Task.Run(Installer.StartApp);
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_installing) e.Cancel = true;
        else _cts.Cancel();
        base.OnClosing(e);
    }

    // Colors of Windows 11 apps, in the mode the user chose for apps.

    private static bool UsesDarkMode() =>
#if DEBUG
        Environment.GetCommandLineArgs().Contains("--dark") ||
#endif
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    private void ApplyColors()
    {
        void Set(string name, string light, string dark)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_dark ? dark : light));
            brush.Freeze();
            Resources[name] = brush;
        }
        Set("Page", "#F3F3F3", "#202020");
        Set("Card", "#FFFFFF", "#2B2B2B");
        Set("Line", "#E0E0E0", "#3D3D3D");
        Set("Button", "#FBFBFB", "#373737");
        Set("Text", "#1B1B1B", "#FFFFFF");
        Set("TextSecondary", "#5C5C5C", "#C8C8C8");
        Set("Accent", "#0067C0", "#4CC2FF");
        Set("OnAccent", "#FFFFFF", "#000000");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int on = _dark ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20 /* dark title bar */, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
