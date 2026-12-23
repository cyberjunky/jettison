using CommunityToolkit.Mvvm.ComponentModel;
using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

/// <summary>A file in the lists of large files and duplicates.</summary>
/// <param name="allowed">Is asked before selecting it: of duplicates, one copy stays.</param>
public sealed partial class DiskFileItem(DiskFile file, DiskTool tool, Action changed, Func<DiskFile, bool>? allowed = null) : ObservableObject
{
    public DiskFile File { get; } = file;
    public string Name => File.Name;
    public string Path => File.Path;
    public string Folder => File.Folder;
    public string Size => Format.Bytes(File.Size);
    public string Detail => File.Protected is { } why ? char.ToUpperInvariant(why[0]) + why[1..] : $"Changed {File.Changed:d}";
    public bool CanSelect => File.Protected is null;

    public bool IsSelected
    {
        get => tool.Selected.Contains(File);
        set
        {
            if (value == IsSelected) return;
            if (!value) tool.Selected.Remove(File);
            else if (CanSelect && allowed?.Invoke(File) != false) tool.Selected.Add(File);
            OnPropertyChanged();   // also when it was not allowed: the box must show that
            changed();
        }
    }

    public void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>A folder with its share of the folder it is in, or the files directly in that folder.</summary>
public sealed class FolderItem(FolderUsage parent, FolderUsage? folder)
{
    public FolderUsage? Folder => folder;
    private long Bytes => folder?.Size ?? parent.OwnSize;
    public string Name => folder?.Name ?? "Files in this folder";
    public string Path => (folder ?? parent).Path;
    public string Glyph => folder is null ? "\uE8A5" : "\uE8B7";
    public double Percent => parent.Size == 0 ? 0 : 100.0 * Bytes / parent.Size;
    public string Share => $"{Percent:0} %";
    public string Size => Format.Bytes(Bytes);
    public string Count => Format.Count(folder?.Files ?? parent.OwnFiles, "file");
}

public sealed record Crumb(FolderUsage Folder)
{
    public override string ToString() => Folder.Name;
}

public sealed partial class LargeFilesPage : Page
{
    private const int MostFolders = 500;
    private readonly LargeFilesTool _tool = App.Current.LargeFiles;
    private FolderUsage? _folder;
    private bool _open;

    public LargeFilesPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Location.Open(_tool);
        _tool.Changed += Show;
        _open = true;
        Show();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _open = false;
        _tool.Changed -= Show;
        Location.Close();
    }

    private void Show()
    {
        Location.Refresh();
        var result = _tool.IsBusy ? null : _tool.Result;
        Empty.Text = _tool.IsBusy ? "" : result is null ? "Choose a location and click Scan. Scanning does not change anything." : result.Files.Count == 0 ? "Nothing found." : "";
        Files.ItemsSource = result?.Files.Select(f => new DiskFileItem(f, _tool, ShowSelection)).ToList();
        ShowView();
        ShowSelection();
        if (result is null) return;
        // After moving files it is still the same tree, so stay where the user was.
        bool same = false;
        for (var f = _folder; f is not null; f = f.Parent) same |= f == result.Root;
        OpenFolder(same ? _folder! : result.Root);
    }

    private void ShowView()
    {
        bool any = !_tool.IsBusy && _tool.Result is not null, folders = Views.SelectedItem == FoldersView;
        Views.Visibility = Ui.VisibleIf(any);
        Files.Visibility = Ui.VisibleIf(any && !folders);
        Folders.Visibility = Crumbs.Visibility = Ui.VisibleIf(any && folders);
    }

    private void ShowSelection() => Bar.Refresh(_tool, _tool.Result is not null,
        _tool.Result is not { } result ? "" : $"Showing the largest {result.Files.Count:N0} of {Format.Count(result.Root.Files, "file")} ({Format.Bytes(result.Root.Size)} in total)"
            + (CleanSession.IsElevated ? "" : ". Folders that require administrator rights are not included."));

    private void OpenFolder(FolderUsage folder)
    {
        _folder = folder;
        var path = new List<Crumb>();
        for (FolderUsage? f = folder; f is not null; f = f.Parent) path.Insert(0, new Crumb(f));
        Crumbs.ItemsSource = path;
        var items = folder.Folders.Where(f => f.Size > 0).Select(f => (f.Size, Item: new FolderItem(folder, f)));
        if (folder.OwnSize > 0) items = items.Append((folder.OwnSize, new FolderItem(folder, null)));
        Folders.ItemsSource = items.OrderByDescending(i => i.Size).Take(MostFolders).Select(i => i.Item).ToList();
    }

    private void OnViewChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_open) ShowView();
    }

    private void OnCrumb(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args) => OpenFolder(((Crumb)args.Item).Folder);

    private void OnFolderClick(object sender, ItemClickEventArgs e)
    {
        if (((FolderItem)e.ClickedItem).Folder is { } folder) OpenFolder(folder);
    }

    private void OnFileClick(object sender, ItemClickEventArgs e)
    {
        var item = (DiskFileItem)e.ClickedItem;
        item.IsSelected = !item.IsSelected;
    }

    private void OnShowInExplorer(object sender, RoutedEventArgs e) => Ui.ShowInExplorer((string)((Button)sender).Tag);
}
