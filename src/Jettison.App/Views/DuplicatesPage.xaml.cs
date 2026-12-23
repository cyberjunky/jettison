using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

/// <summary>One card: a file and all its copies. The last copy cannot be selected.</summary>
public sealed class DuplicateItem(DuplicateGroup group, DiskTool tool, Action changed)
{
    public DuplicateGroup Group => group;
    public string Title => group.Files[0].Name;
    public string Detail => $"{group.Files.Count} × {Format.Bytes(group.Size)} · {Format.Bytes(group.Extra)} can be freed";
    public List<DiskFileItem> Files { get; } =
        [.. group.Files.Select(f => new DiskFileItem(f, tool, changed, x => group.Files.Any(other => other != x && !tool.Selected.Contains(other))))];
}

public sealed partial class DuplicatesPage : Page
{
    private const int MostGroups = 1000;
    private readonly DuplicatesTool _tool = App.Current.Duplicates;
    private List<DuplicateItem> _items = [];

    public DuplicatesPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Location.Open(_tool);
        _tool.Changed += Show;
        Show();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _tool.Changed -= Show;
        Location.Close();
    }

    private void Show()
    {
        Location.Refresh();
        var result = _tool.IsBusy ? null : _tool.Result;
        _items = result?.Take(MostGroups).Select(g => new DuplicateItem(g, _tool, ShowSelection)).ToList() ?? [];
        Groups.ItemsSource = _items;
        Choices.Visibility = Ui.VisibleIf(_items.Count > 0);
        Empty.Text = _tool.IsBusy ? "" : result is null ? "Choose a location and click Scan. Scanning does not change anything." : result.Count == 0 ? "No duplicates found." : "";
        ShowSelection();
    }

    private void ShowSelection() => Bar.Refresh(_tool, _tool.Result is { Count: > 0 },
        _tool.Result is not { } result ? "" : $"{Format.Count(result.Count, "file")} with duplicates, {Format.Bytes(result.Sum(g => g.Extra))} can be freed"
            + (result.Count > MostGroups ? $". Only the largest {MostGroups:N0} are shown." : ""));

    private void Select(Func<DuplicateGroup, IEnumerable<DiskFile>> extra)
    {
        // Only what is shown: nobody should move files that were not in the list.
        _tool.Selected.Clear();
        foreach (var item in _items) _tool.Selected.UnionWith(extra(item.Group));
        foreach (var file in _items.SelectMany(i => i.Files)) file.Refresh();
        ShowSelection();
    }

    private void OnKeepOldest(object sender, RoutedEventArgs e) => Select(g => g.Files.Skip(1));
    private void OnKeepNewest(object sender, RoutedEventArgs e) => Select(g => g.Files.SkipLast(1));
    private void OnSelectNothing(object sender, RoutedEventArgs e) => Select(_ => []);

    private void OnShowInExplorer(object sender, RoutedEventArgs e) => Ui.ShowInExplorer((string)((Button)sender).Tag);
}
