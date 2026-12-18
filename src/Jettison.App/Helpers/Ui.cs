using System.Diagnostics;
using Jettison.App.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Jettison.App.Helpers;

public static class Ui
{
    public static string When(DateTime v)
    {
        var today = DateTime.Today;
        string time = v.ToString("t");
        if (v.Date == today) return $"Today {time}";
        if (v.Date == today.AddDays(-1)) return $"Yesterday {time}";
        if ((today - v.Date).TotalDays < 7) return $"{v:dddd} {time}";
        return v.ToString("g");
    }

    public static Brush Res(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b ? b : new SolidColorBrush(Colors.Gray);

    public static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    /// <summary>
    /// The one way to show a ContentDialog. It waits until the main window's content is loaded (a
    /// dialog needs its XamlRoot), shows dialogs one at a time (WinUI allows only one open dialog),
    /// and reports failures instead of throwing. Returns None if the dialog could not be shown.
    /// </summary>
    public static async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        var window = App.Current.MainWindow;
        if (window is null) return ContentDialogResult.None;
        await DialogGate.WaitAsync();
        try
        {
            var root = await WaitForXamlRootAsync(window);
            if (root is null) return ContentDialogResult.None;
            dialog.XamlRoot = root;
            dialog.Style ??= Application.Current.Resources["DefaultContentDialogStyle"] as Style;
            return await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dialog", ex);
            window.ShowError("A dialog could not be shown", ex.Message);
            return ContentDialogResult.None;
        }
        finally
        {
            DialogGate.Release();
        }
    }

    private static async Task<XamlRoot?> WaitForXamlRootAsync(Window window)
    {
        // Right after navigation or window creation the content may not be loaded yet.
        for (int i = 0; i < 100; i++)
        {
            if (window.Content is FrameworkElement { XamlRoot: { } root, IsLoaded: true }) return root;
            await Task.Delay(20);
        }
        return null;
    }

    public static async Task MessageAsync(string title, string message) =>
        await ShowDialogAsync(new ContentDialog
        {
            Title = title, CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close,
            Content = new ScrollViewer { Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
        });

    public static async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive = false) =>
        await ShowDialogAsync(new ContentDialog
        {
            Title = title, PrimaryButtonText = primary, CloseButtonText = "Cancel",
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
            Content = new ScrollViewer { Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } },
        }) == ContentDialogResult.Primary;

    /// <summary>The same with a choice below the text. Returns whether the user agreed, and the choice.</summary>
    public static async Task<(bool Agreed, bool Also)> ConfirmAsync(string title, string message, string primary, bool destructive, string choice, bool chosen)
    {
        var box = new CheckBox { IsChecked = chosen, Content = new TextBlock { Text = choice, TextWrapping = TextWrapping.Wrap } };
        bool agreed = await ShowDialogAsync(new ContentDialog
        {
            Title = title, PrimaryButtonText = primary, CloseButtonText = "Cancel",
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
            Content = new ScrollViewer
            {
                Content = new StackPanel { Spacing = 16, Children = { new TextBlock { Text = message.TrimEnd(), TextWrapping = TextWrapping.Wrap }, box } },
            },
        }) == ContentDialogResult.Primary;
        return (agreed, box.IsChecked == true);
    }

    /// <summary>By full path: this app can run as administrator, so it must not start whatever happens to have this name.</summary>
    private static string WindowsProgram(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), name);

    /// <summary>Shows a file or folder in File Explorer, or the nearest folder that exists.</summary>
    public static void ShowInExplorer(string path)
    {
        if (File.Exists(path)) { Process.Start(WindowsProgram("explorer.exe"), $"/select,\"{path}\""); return; }
        string? folder = path;
        while (folder is not null && !Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
        if (folder is not null) Process.Start(WindowsProgram("explorer.exe"), $"\"{folder}\"");
    }

    /// <summary>Opens a web page through Explorer, so the browser does not run as administrator when this app does.</summary>
    public static void OpenLink(string url) => Process.Start(WindowsProgram("explorer.exe"), $"\"{url}\"");

    public static void OpenTextFile(string path)
    {
        if (File.Exists(path)) Process.Start(WindowsProgram(@"System32\notepad.exe"), $"\"{path}\"");
        else App.Current.MainWindow?.ShowError("The log no longer exists", path);
    }

    public static void Copy(string text)
    {
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
    }
}
