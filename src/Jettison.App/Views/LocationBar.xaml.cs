using System.ComponentModel;
using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Model;
using Jettison.Core.Sys;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Jettison.App.Views;

public sealed record Place(string Name, string Path)
{
    public override string ToString() => Name;
}

/// <summary>Where to look, the button to start, and the progress: shared by the pages for large files and duplicates.</summary>
public sealed partial class LocationBar : UserControl
{
    private DiskTool _tool = null!;

    public LocationBar() => InitializeComponent();

    public void Open(DiskTool tool)
    {
        _tool = tool;
        tool.PropertyChanged += OnProgress;
        var places = new List<Place> { new("My files", App.Current.Session.CreateContext()["USERPROFILE"]) };
        if (Program.DemoDirectory is null)
            foreach (var drive in DriveInfo.GetDrives())
                try
                {
                    if (!LocalDisk.Is(drive)) continue;
                    places.Add(new($"{(drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : "Local disk")} ({drive.Name.TrimEnd('\\')})", drive.Name));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // just disconnected
        if (tool.Folder is { } folder && !places.Any(p => p.Path == folder)) places.Add(new(folder, folder));
        Places.ItemsSource = places;
        Places.SelectedItem = places.Find(p => p.Path == tool.Folder) ?? places[0];
        Refresh();
    }

    public void Close() => _tool.PropertyChanged -= OnProgress;

    public void Refresh()
    {
        Places.IsEnabled = ChooseButton.IsEnabled = !_tool.IsBusy;
        ScanButton.Visibility = Ui.VisibleIf(!_tool.IsBusy);
        CancelButton.Visibility = Busy.Visibility = Ui.VisibleIf(_tool.IsBusy);
        ShowProgress();
    }

    private void OnProgress(object? sender, PropertyChangedEventArgs e) => ShowProgress();

    private void ShowProgress()
    {
        Bar.IsIndeterminate = _tool.Percent < 0;
        Bar.Value = Math.Max(0, _tool.Percent);
        BusyText.Text = (_tool.Bytes > 0 ? $"{Format.Bytes(_tool.Bytes)} · " : "") + _tool.Activity;
    }

    private async void OnScan(object sender, RoutedEventArgs e)
    {
        if (Places.SelectedItem is Place place) await _tool.ScanAsync(place.Path);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _tool.Cancel();

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker(App.Current.MainWindow!.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        var places = ((List<Place>)Places.ItemsSource).ToList();
        var place = places.Find(p => p.Path.Equals(folder.Path, StringComparison.OrdinalIgnoreCase));
        if (place is null) places.Add(place = new(folder.Path, folder.Path));
        Places.ItemsSource = places;
        Places.SelectedItem = place;
    }
}
