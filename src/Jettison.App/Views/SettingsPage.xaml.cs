using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Config;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Jettison.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly Settings _settings = App.Current.Settings;
    private bool _loaded;

    public SettingsPage()
    {
        InitializeComponent();
        FileBackup.SelectedIndex = (int)_settings.FileBackup;
        RegistryBackup.IsOn = _settings.BackupRegistry;
        KeepDays.Value = _settings.KeepBackupsDays;
        TempDays.Value = _settings.TempDays;
        LogDays.Value = _settings.LogDays;
        BackupFolder.Text = $"Backups are in {App.Current.Backups.Folder}.";
        VersionText.Text = $"Version {Updater.Current} · {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}";
        UpdatesSwitch.IsOn = _settings.CheckForUpdates;
        ShowLastCheck();
        ShowExclusions();
        // RadioButtons reports its first selection after the page has loaded.
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(() => _loaded = true);
    }

    private void OnChanged(object sender, object e)
    {
        if (!_loaded) return;
        if (FileBackup.SelectedIndex >= 0) _settings.FileBackup = (FileBackupMode)FileBackup.SelectedIndex;
        _settings.BackupRegistry = RegistryBackup.IsOn;
        bool checkNow = UpdatesSwitch.IsOn && !_settings.CheckForUpdates;
        _settings.CheckForUpdates = UpdatesSwitch.IsOn;
        App.Current.SaveSettings();
        if (checkNow) _ = App.Current.Updates.CheckIfDueAsync();
    }

    private void ShowLastCheck() => UpdatesText.Text = App.Current.Updates.LastCheck is { } last ? $"Last check: {Ui.When(last)}" : "Not checked yet";

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdatesBusy.IsActive = true;
        try { await App.Current.Updates.CheckAndShowAsync(); }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
            UpdatesBusy.IsActive = false;
            ShowLastCheck();
        }
    }

    private void OnDonatePayPal(object sender, RoutedEventArgs e) => Ui.OpenLink(MainWindow.PayPalPage);
    private void OnSponsorGitHub(object sender, RoutedEventArgs e) => Ui.OpenLink(MainWindow.SponsorPage);

    private async void OnShowReleaseNotes(object sender, RoutedEventArgs e) => await Updater.ShowReleaseNotesAsync();

    private void OnNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loaded) return;
        if (double.IsNaN(args.NewValue)) { sender.Value = args.OldValue; return; }   // the box was emptied
        _settings.KeepBackupsDays = (int)KeepDays.Value;
        _settings.TempDays = (int)TempDays.Value;
        _settings.LogDays = (int)LogDays.Value;
        App.Current.SaveSettings();
    }

    private void ShowExclusions() => Exclusions.ItemsSource = _settings.Exclusions.Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    private async void OnAddExclusion(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker(App.Current.MainWindow!.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        if (await picker.PickSingleFolderAsync() is not { } folder || _settings.Exclusions.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) return;
        _settings.Exclusions.Add(folder.Path);
        App.Current.SaveSettings();
        ShowExclusions();
    }

    private void OnRemoveExclusion(object sender, RoutedEventArgs e)
    {
        _settings.Exclusions.Remove((string)((Button)sender).Tag);
        App.Current.SaveSettings();
        ShowExclusions();
    }

    private async void OnShowLicense(object sender, RoutedEventArgs e) =>
        await Ui.MessageAsync("License", await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "LICENSE.txt")));
}
