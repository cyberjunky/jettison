using Jettison.App.Services;
using Jettison.Core.Cleaning;
using Jettison.Core.Config;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Jettison.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            CrashLog.Write("UI", e.Exception);
            e.Handled = true;
            MainWindow?.ShowError("Unexpected error", e.Exception.Message);
        };
        SafeSynchronizationContext.Unhandled = ex => MainWindow?.ShowError("Unexpected error", ex.Message);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("Fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("Task", e.Exception);
            e.SetObserved();
        };
    }

    public static new App Current => (App)Application.Current;
    public MainWindow? MainWindow { get; private set; }
    public AppData Data { get; private set; } = null!;
    public Settings Settings { get; private set; } = null!;
    public BackupStore Backups { get; private set; } = null!;
    public CleanSession Session { get; private set; } = null!;
    public LargeFilesTool LargeFiles { get; private set; } = null!;
    public DuplicatesTool Duplicates { get; private set; } = null!;
    public DockerWatcher DockerWatcher { get; private set; } = null!;
    public DonatePrompt Donate { get; private set; } = null!;
    public Updater Updates { get; private set; } = null!;
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");

    public void SaveSettings()
    {
        try { Data.SaveSettings(Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MainWindow?.ShowError("The settings could not be saved", ex.Message); }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        Data = new AppData(Program.DemoDirectory is { } demo ? Path.Combine(demo, "data") : AppData.DefaultFolder);
        Settings = Data.LoadSettings();
        Donate = new DonatePrompt(Path.Combine(Data.Folder, "donate.json"));
        Backups = Program.DemoDirectory is { } folder
            ? BackupStore.ForFolder(Path.Combine(folder, "backups"))
            : BackupStore.ForThisPc(Core.Sys.CleanContext.ProcessIsElevated);
        Session = new CleanSession(this);
        LargeFiles = new LargeFilesTool(this);
        Duplicates = new DuplicatesTool(this);
        DockerWatcher = new DockerWatcher(this);

        Updates = new Updater(this);
        MainWindow = new MainWindow();
        MainWindow.Closed += (_, _) =>
        {
            Session.Cancel();
            LargeFiles.Cancel();
            Duplicates.Cancel();
            MainWindow.SavePlacement();
        };
        MainWindow.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) _ = Session.RefreshRunningAsync();
        };
        MainWindow.Activate();
        MainWindow.ApplyStartupState();
        MainWindow.ScheduleDonatePrompt();
        AppInstance.GetCurrent().Activated += (_, _) => dispatcher.TryEnqueue(MainWindow.BringToFront);

        DockerWatcher.Start();
        _ = Updates.ShowWhatsNewOnceAsync();
        _ = Task.Run(() => Backups.RemoveOlderThan(Settings.KeepBackupsDays));
    }
}
