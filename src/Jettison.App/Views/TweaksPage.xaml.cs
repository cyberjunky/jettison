using System.ComponentModel;
using System.Text;
using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

public sealed partial class TweakView(Tweak tweak, TweakManager manager, bool canChange) : INotifyPropertyChanged
{
    private TweakState _state;
    private SavedTweak? _saved;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Tweak Tweak { get; } = tweak;
    public string Name => Tweak.Name;
    public string Description => Tweak.Description;
    public bool CanChange { get; } = canChange;
    public bool IsOn => _state == TweakState.On;
    /// <summary>Switched on in Jettison, so Undo puts back what was there before.</summary>
    public bool CanUndo => _saved is not null && _state != TweakState.Off;
    /// <summary>Applied by the user in Windows or by another program: what was there before is not known.</summary>
    public bool IsOnByOthers => IsOn && _saved is null;
    public Visibility AdminVisibility => Ui.VisibleIf(Tweak.NeedsAdmin);
    public Visibility UndoVisibility => Ui.VisibleIf(CanUndo && _state == TweakState.Partly);
    public Visibility StatusVisibility => Ui.VisibleIf(Status.Length > 0);

    public string Status => (_state, _saved) switch
    {
        (TweakState.On, { } s) => $"Applied by Jettison ({Ui.When(s.Applied)}). Switching it off puts back what you had.",
        (TweakState.On, null) => "Already applied, but not by Jettison. Switching it off sets the default of Windows.",
        (TweakState.Partly, { }) => "Partly applied: something changed it after you switched it on.",
        (TweakState.Partly, null) => "Partly applied already, but not by Jettison.",
        _ => "",
    };

    public string Notes => Tweak.Effect switch
    {
        TweakEffect.Explorer => "You see it right away, or after File Explorer restarts.",
        TweakEffect.App => "You see it the next time you open the app.",
        TweakEffect.SignIn => "Works after you sign out of Windows and sign in again.",
        TweakEffect.Restart => "Works after you restart Windows.",
        _ => "Works right away.",
    } + (Tweak.IsPolicy ? " Windows or the app can say that your organization manages this setting, because it is a policy." : "");

    public string Details { get; private set; } = "";

    public void Refresh(IReadOnlyDictionary<string, SavedTweak> saved)
    {
        _state = manager.State(Tweak);
        _saved = saved.GetValueOrDefault(Tweak.Id);
        static string Show(object? data) => data switch { null => "not set", "" => "empty", _ => data.ToString()! };
        var text = new StringBuilder("Changes in the registry:");
        foreach (var key in Tweak.Values.GroupBy(v => v.KeyName))
        {
            text.Append($"\n{key.Key}");
            foreach (var v in key) text.Append($"\n    {(v.Name.Length == 0 ? "(Default)" : v.Name)}: {Show(v.On)} when applied  (now: {Show(manager.Current(v))})");
        }
        Details = text.ToString();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));   // everything
    }
}

/// <summary>The tweaks of one group. Each switch works right away, and can be switched off again.</summary>
public sealed partial class TweaksPage : Page
{
    /// <summary>A change waits for a restart of File Explorer. Also after going to another page.</summary>
    private static bool s_explorerWaits;

    private readonly TweakManager _manager = new(App.Current.Session.CreateContext(), App.Current.Data.Folder);
    private List<TweakView> _views = [];

    public TweaksPage() => InitializeComponent();

    public static string Title(TweakGroup group) => group switch
    {
        TweakGroup.Privacy => "Privacy and ads",
        TweakGroup.Ai => "Copilot and AI",
        TweakGroup.Taskbar => "Taskbar and Start",
        TweakGroup.Explorer => "File Explorer",
        _ => "System",
    };

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var group = (TweakGroup)e.Parameter;
        Header.Text = Title(group);
        // As another user, the switches would change the settings of that account.
        bool otherUser = Program.DemoDirectory is null && MainWindow.RunsAsAnotherUser();
        Intro.Text = otherUser
            ? "Jettison runs as another user than the one who is signed in. Start it normally to change these settings."
            : "Switch on what you like. Jettison remembers what you had, so you can always switch it off again. Open a row to see exactly what it changes.";
        _views = [.. TweakCatalog.For(group, Environment.OSVersion.Version.Build)
            .Select(t => new TweakView(t, _manager, !otherUser && (CleanSession.IsElevated || !t.NeedsAdmin)))];
        AdminInfo.IsOpen = !otherUser && _views.Any(v => !v.CanChange);
        Refresh();
        List.ItemsSource = _views;
    }

    private void Refresh()
    {
        IReadOnlyDictionary<string, SavedTweak> saved;
        try { saved = _manager.Saved(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            saved = new Dictionary<string, SavedTweak>();
            App.Current.MainWindow!.ShowError("The earlier settings cannot be read", ex.Message);
        }
        foreach (var view in _views) view.Refresh(saved);
        UndoAllButton.IsEnabled = _views.Any(v => v.CanUndo && v.CanChange);
        ExplorerInfo.IsOpen = s_explorerWaits && _views.Any(v => v.Tweak.Effect == TweakEffect.Explorer);
    }

    private async void OnToggled(object sender, RoutedEventArgs e)
    {
        var toggle = (ToggleSwitch)sender;
        if (toggle.Tag is not TweakView view || toggle.IsOn == view.IsOn) return;   // set by the page itself
        bool on = toggle.IsOn;
        if (on || !view.IsOnByOthers || await ConfirmDefaultAsync(view)) Change([view], on);
        toggle.IsOn = view.IsOn;   // back, if it did not work or was cancelled
    }

    private static Task<bool> ConfirmDefaultAsync(TweakView view) =>
        Ui.ConfirmAsync("Go back to the default of Windows?",
            $"\"{view.Name}\" was already applied, but not by Jettison. If you switch it off, Windows does what it normally does, and this no longer applies:\n\n{view.Description}\n\nYou can switch it on again at any time.",
            "Switch off", destructive: true);

    private void OnUndo(object sender, RoutedEventArgs e) => Change([(TweakView)((Button)sender).Tag], on: false);

    private async void OnUndoAll(object sender, RoutedEventArgs e)
    {
        var views = _views.Where(v => v.CanUndo && v.CanChange).ToList();
        int blocked = _views.Count(v => v.CanUndo && !v.CanChange);
        if (await Ui.ConfirmAsync("Undo everything on this page?",
                "What you had before comes back for:\n\n" + string.Join("\n", views.Select(v => "• " + v.Name))
                + (blocked > 0 ? $"\n\n{blocked} more can only be undone as administrator." : ""), "Undo all"))
            Change(views, on: false);
    }

    private void Change(List<TweakView> views, bool on)
    {
        var problems = new List<string>();
        foreach (var view in views)
        {
            try
            {
                if (on) _manager.Apply(view.Tweak); else _manager.Undo(view.Tweak);
                if (view.Tweak.Effect == TweakEffect.Explorer) s_explorerWaits = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashLog.Write("Tweak", ex);
                problems.Add($"{view.Name}: {ex.Message}");
            }
        }
        if (Program.DemoDirectory is null) _ = Task.Run(ShellRefresh.Notify);
        Refresh();
        if (problems.Count > 0) App.Current.MainWindow!.ShowError("Not changed", string.Join("\n", problems));
    }

    private void OnExplorerInfoClosed(InfoBar sender, object args) => s_explorerWaits = false;

    private async void OnRestartExplorer(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync("Restart File Explorer?",
                "The taskbar disappears for a moment and open folder windows close. Copying or moving that is going on in File Explorer stops, so let that finish first. Your other programs stay open.", "Restart")) return;
        RestartExplorerButton.IsEnabled = false;
        try
        {
            if (Program.DemoDirectory is null && !await ShellRefresh.RestartExplorerAsync())
            {
                App.Current.MainWindow!.ShowError("File Explorer did not start again", "Press Ctrl+Shift+Esc, choose Run new task, and type explorer.");
                return;
            }
            s_explorerWaits = ExplorerInfo.IsOpen = false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        {
            App.Current.MainWindow!.ShowError("File Explorer could not be restarted", ex.Message);
        }
        finally { RestartExplorerButton.IsEnabled = true; }
    }

    private void OnRestartAsAdministrator(object sender, RoutedEventArgs e)
    {
        if (Program.RelaunchElevated()) App.Current.MainWindow!.Close();
    }
}
