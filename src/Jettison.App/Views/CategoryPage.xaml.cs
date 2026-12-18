using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

public sealed partial class FindingItem(Finding finding) : ObservableObject
{
    public Finding Finding { get; } = finding;
    public string Title => Finding.Title;
    public string Location => Finding.Location;
    public string Reason => string.Join(" ", new[]
    {
        Finding.Reason,
        CanSelect ? "" : "Needs administrator rights.",
        App.Current.Session.WaitsFor(Finding) is { } program ? $"Close {ProgramNames.Friendly(program)} first to clean this." : "",
        Finding.Kept ?? "",
    }.Where(t => t.Length > 0));
    public Visibility ReasonVisibility => Ui.VisibleIf(Reason.Length > 0);
    public bool CanSelect => CleanSession.CanClean(Finding);
    public string Size => Finding is RegistryFinding ? "" : Format.Bytes(Finding is DockerFinding { Kind: DockerKind.Disk } disk ? disk.FileSize : Finding.Size);
    public string Count => Finding is RegistryFinding or DockerFinding ? "" : Format.Count(Finding.Count, "file");
    public Visibility FileVisibility => Ui.VisibleIf(Finding is FileFinding);

    public bool IsSelected
    {
        get => Finding.Selected;
        set
        {
            if (Finding.Selected == value || !CanSelect) return;
            Finding.Selected = value;
            OnPropertyChanged();
        }
    }
}

/// <summary>All findings of one category, to look at and select one by one.</summary>
public sealed partial class CategoryPage : Page
{
    private readonly CleanSession _session = App.Current.Session;
    private Category _category = null!;
    private List<FindingItem> _items = [];
    private bool _bulk;

    public CategoryPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _category = Scanner.Category((string)e.Parameter);
        Header.Text = _category.Name;
        Intro.Text = _category.Description;
        Bar.Scope = () => _session.Result?.In(_category.Id) ?? [];
        _session.Changed += Load;
        Load();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _session.Changed -= Load;

    private void Load()
    {
        foreach (var item in _items) item.PropertyChanged -= OnItemChanged;
        _items = _session.State == SessionState.Scanning ? [] : [.. (_session.Result?.In(_category.Id) ?? []).Select(f => new FindingItem(f))];
        foreach (var item in _items) item.PropertyChanged += OnItemChanged;
        Filter();
    }

    private List<FindingItem> Visible() => (List<FindingItem>)Items.ItemsSource;

    private void Filter()
    {
        string text = Search.Text.Trim();
        Items.ItemsSource = text.Length == 0 ? _items
            : _items.Where(i => i.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase) || i.Location.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Empty.Text = _session.State == SessionState.Scanning ? "Scanning…" : _items.Count > 0 ? "No items match your search." : "Nothing found.";
        Empty.Visibility = Ui.VisibleIf(Visible().Count == 0);
        Refresh();
    }

    private void Refresh()
    {
        var possible = Visible().Where(i => i.CanSelect).ToList();
        int selected = possible.Count(i => i.IsSelected);
        All.IsEnabled = possible.Count > 0;
        All.IsChecked = selected == 0 ? false : selected == possible.Count ? true : null;
        Bar.Refresh();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_bulk) Refresh();
    }

    private void OnToggleAll(object sender, RoutedEventArgs e)
    {
        // The click already changed the box, so look at the items. With a search, only what is shown.
        var possible = Visible().Where(i => i.CanSelect).ToList();
        bool on = !possible.All(i => i.IsSelected);
        _bulk = true;
        foreach (var item in possible) item.IsSelected = on;
        _bulk = false;
        Refresh();
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        var item = (FindingItem)e.ClickedItem;
        item.IsSelected = !item.IsSelected;
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.Current.MainWindow!.GoBack();

    private void OnSearch(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Filter();

    private void OnFocusSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Search.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private static FindingItem Item(object sender) => (FindingItem)((MenuFlyoutItem)sender).Tag;

    private async void OnShowFiles(object sender, RoutedEventArgs e)
    {
        if (Item(sender).Finding is not FileFinding finding) return;
        const int most = 2000;
        var lines = finding.Files.OrderByDescending(f => f.Size).Take(most).Select(f => $"{Format.Bytes(f.Size),12}   {f.Path}").ToList();
        if (finding.Files.Count > most) lines.Add($"… and {finding.Files.Count - most:N0} smaller files");
        if (finding.Files.Count == 0) lines.AddRange(finding.Directories);
        await Ui.ShowDialogAsync(new ContentDialog
        {
            Title = $"{finding.Title} · {Format.Count(finding.Files.Count, "file")}",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            Resources = { ["ContentDialogMaxWidth"] = 900.0 },
            Content = new ListView
            {
                ItemsSource = lines, SelectionMode = ListViewSelectionMode.None, Width = 800, Height = 420,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
            },
        });
    }

    private void OnOpenLocation(object sender, RoutedEventArgs e) => Ui.ShowInExplorer(Item(sender).Location);

    private void OnCopy(object sender, RoutedEventArgs e) => Ui.Copy(Item(sender).Location);

    private void OnExclude(object sender, RoutedEventArgs e)
    {
        if (Item(sender).Finding is not FileFinding finding) return;
        var settings = App.Current.Settings;
        // A finding of one file, such as a shortcut, lies in a folder with other things.
        foreach (string root in finding.Files.Count == 1 ? new List<string> { finding.Files[0].Path } : finding.Roots)
            if (!settings.Exclusions.Contains(root, StringComparer.OrdinalIgnoreCase)) settings.Exclusions.Add(root);
        App.Current.SaveSettings();
        _session.Result?.Remove(new List<Finding> { finding });
        _session.NotifyChanged();
        App.Current.MainWindow!.ShowInfo(InfoBarSeverity.Success, "", $"“{finding.Title}” will not be cleaned any more. You can change this in Settings.");
    }
}
