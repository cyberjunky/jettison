using Jettison.App.Services;
using Jettison.App.Views;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Tweaks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;

namespace Jettison.App;

public sealed partial class MainWindow : Window
{
    /// <summary>Every page of the menu; the three kinds of findings share one page, and so do the tweaks.</summary>
    private static readonly Dictionary<string, (Type Page, object? Parameter)> Pages = new()
    {
        ["home"] = (typeof(HomePage), null),
        ["files"] = (typeof(AreaPage), CleanArea.Files),
        ["leftovers"] = (typeof(AreaPage), CleanArea.Leftovers),
        ["registry"] = (typeof(AreaPage), CleanArea.Registry),
        ["large"] = (typeof(LargeFilesPage), null),
        ["duplicates"] = (typeof(DuplicatesPage), null),
        ["privacy"] = (typeof(TweaksPage), TweakGroup.Privacy),
        ["ai"] = (typeof(TweaksPage), TweakGroup.Ai),
        ["taskbar"] = (typeof(TweaksPage), TweakGroup.Taskbar),
        ["explorer"] = (typeof(TweaksPage), TweakGroup.Explorer),
        ["system"] = (typeof(TweaksPage), TweakGroup.System),
        ["backups"] = (typeof(BackupsPage), null),
        ["activity"] = (typeof(ActivityPage), null),
        ["settings"] = (typeof(SettingsPage), null),
    };

    private string _current = "";

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(App.IconPath);
        SetInitialSize();

        if (RunsAsAnotherUser())
            ShowInfo(InfoBarSeverity.Warning, "Jettison runs as another user",
                $"Your own temporary files and settings are not found: this is the account {Environment.UserName}, not the account that is signed in.");

        Navigate(Program.StartPage is { } page && Pages.ContainsKey(page) ? page : "home");
    }

    public static bool RunsAsAnotherUser() =>
        Native.Session.SignedInUser() is { Length: > 0 } user && !user.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase);

    public void Navigate(string tag)
    {
        if (_current == tag && ContentFrame.CurrentSourcePageType == Pages[tag].Page) return;
        ContentFrame.Navigate(Pages[tag].Page, Pages[tag].Parameter, new EntranceNavigationTransitionInfo());
    }

    /// <summary>Opens the findings of one category, on top of its area.</summary>
    public void OpenCategory(string categoryId) =>
        ContentFrame.Navigate(typeof(CategoryPage), categoryId, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });

    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args) =>
        Navigate(args.IsSettingsInvoked ? "settings" : (string)args.InvokedItemContainer.Tag);

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        if (GlobalInfo.Severity == InfoBarSeverity.Success) GlobalInfo.IsOpen = false;   // about the previous page
        // Keep the selection in sync, also when navigating back and on the details of a category.
        _current = e.SourcePageType == typeof(CategoryPage)
            ? Pages.First(p => p.Value.Parameter is CleanArea a && a == Core.Scanning.Scanner.Category((string)e.Parameter).Area).Key
            : Pages.First(p => p.Value.Page == e.SourcePageType && Equals(p.Value.Parameter, e.Parameter)).Key;
        Nav.SelectedItem = _current == "settings" ? Nav.SettingsItem
            : Nav.MenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == _current);
    }

    private void OnBackRequested(TitleBar sender, object args) => GoBack();

    public void GoBack()
    {
        if (ContentFrame.CanGoBack) ContentFrame.GoBack();
    }

    private void OnPaneToggleRequested(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    public void ShowInfo(InfoBarSeverity severity, string title, string message)
    {
        GlobalInfo.Severity = severity;
        GlobalInfo.Title = title;
        GlobalInfo.Message = message;
        GlobalInfo.IsOpen = true;
    }

    public void ShowError(string title, string message) => ShowInfo(InfoBarSeverity.Error, title, message);

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Native.User32.SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    // ------------------------------------------------------------ size and position

    private RectInt32 _normalBounds;
    private bool _startMaximized;

    /// <summary>
    /// Restores the remembered placement, or uses the design size. AppWindow sizes are physical
    /// pixels: the design size (effective pixels) is scaled by the window's DPI, and every
    /// placement is kept within the work area of a monitor that is present now.
    /// </summary>
    private void SetInitialSize()
    {
        double scale = Native.User32.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(760 * scale);
            p.PreferredMinimumHeight = (int)(560 * scale);
        }

        if (Program.DemoDirectory is null && WindowPlacement.Load() is { } saved)
        {
            // The monitor may have been removed or rearranged: use the nearest one and clamp to it.
            var area = DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.Nearest).WorkArea;
            int w = Math.Min(saved.Width, area.Width), h = Math.Min(saved.Height, area.Height);
            int x = Math.Clamp(saved.X, area.X, area.X + area.Width - w);
            int y = Math.Clamp(saved.Y, area.Y, area.Y + area.Height - h);
            AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
            _startMaximized = saved.Maximized;
        }
        else
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int w = Math.Min((int)(1180 * scale), (int)(area.Width * 0.92)), h = Math.Min((int)(820 * scale), (int)(area.Height * 0.92));
            AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        }
        _normalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);

        // Track the restored bounds, so a maximized window still remembers where it goes back to.
        AppWindow.Changed += (sender, args) =>
        {
            if ((args.DidPositionChange || args.DidSizeChange) && sender.IsVisible
                && sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
                _normalBounds = new RectInt32(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
        };
    }

    /// <summary>Called once after the window is first shown.</summary>
    public void ApplyStartupState()
    {
        if (!_startMaximized) return;
        // The first activation applies the normal show state; maximize after it has been processed.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => (AppWindow.Presenter as OverlappedPresenter)?.Maximize());
    }

    public void SavePlacement()
    {
        if (Program.DemoDirectory is not null) return;
        WindowPlacement.Save(new WindowPlacementData(_normalBounds.X, _normalBounds.Y, _normalBounds.Width, _normalBounds.Height,
            AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized }));
    }

    // ------------------------------------------------------------ donation prompt

    public const string PayPalPage = "https://www.paypal.me/cyberjunkynl/", SponsorPage = "https://github.com/sponsors/cyberjunky";
    private static readonly TimeSpan DonateWaitAfterOpen = TimeSpan.FromSeconds(Program.AskDonation ? 2 : 20);
    private static readonly TimeSpan DonateRetry = TimeSpan.FromSeconds(5);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _donateTimer;

    /// <summary>
    /// Asks <see cref="DonatePrompt"/> 20 s after the window opens and shows the card when it says so, but not
    /// while the window is minimized, a dialog is open, or a scan or cleanup is running: then it tries again every 5 s.
    /// </summary>
    public void ScheduleDonatePrompt()
    {
        if (_donateTimer is not null || DonateCard.Visibility == Visibility.Visible) return;
        bool? due = null;
        _donateTimer = DispatcherQueue.CreateTimer();
        _donateTimer.IsRepeating = false;
        _donateTimer.Interval = DonateWaitAfterOpen;
        _donateTimer.Tick += async (timer, _) =>
        {
            if (Program.AskDonation) due = true;
            due ??= await Task.Run(() => App.Current.Donate.ShouldShow());
            if (due != true) { _donateTimer = null; return; }

            bool minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
            bool dialogOpen = Content.XamlRoot is { } root
                && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child is ContentDialog);
            if (minimized || dialogOpen || App.Current.Session.IsBusy || App.Current.LargeFiles.IsBusy || App.Current.Duplicates.IsBusy)
            {
                timer.Interval = DonateRetry;
                timer.Start();
                return;
            }
            _donateTimer = null;
            DonateCard.Visibility = Visibility.Visible;
        };
        _donateTimer.Start();
    }

    private void FinishDonate(DonateAnswer answer)
    {
        DonateCard.Visibility = Visibility.Collapsed;
        _ = Task.Run(() => App.Current.Donate.Answer(answer));
    }

    private void OnDonatePayPal(object sender, RoutedEventArgs e)
    {
        Helpers.Ui.OpenLink(PayPalPage);
        FinishDonate(DonateAnswer.Donated);
    }

    private void OnDonateGitHub(object sender, RoutedEventArgs e)
    {
        Helpers.Ui.OpenLink(SponsorPage);
        FinishDonate(DonateAnswer.Donated);
    }

    private void OnDonateLater(object sender, RoutedEventArgs e) => FinishDonate(DonateAnswer.Later);
    private void OnDonateNever(object sender, RoutedEventArgs e) => FinishDonate(DonateAnswer.Never);
}
