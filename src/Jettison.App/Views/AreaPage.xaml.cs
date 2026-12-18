using CommunityToolkit.Mvvm.ComponentModel;
using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Jettison.App.Views;

public sealed record CategoryGroup(string Name, List<CategoryItem> Items);

/// <summary>One card: a category with what was found in it.</summary>
public sealed partial class CategoryItem : ObservableObject
{
    private readonly Category _category;
    private readonly List<Finding> _findings;

    public CategoryItem(Category category, IReadOnlyList<Finding> findings)
    {
        _category = category;
        _findings = [.. findings];
        IsChecked = State();
    }

    public string Id => _category.Id;
    public string Name => _category.Name;
    /// <summary>When only things are left that the last cleanup could not remove: why, instead of the usual text.</summary>
    public string Description => HasFindings && _findings.All(f => f.Kept is not null)
        ? string.Join(" ", _findings.Select(f => f.Kept).Distinct()) + " Try again later or after a restart of Windows." : _category.Description;
    public string Glyph => _category.Glyph;
    public bool HasFindings => _findings.Count > 0;
    public bool CanSelect => _findings.Any(CleanSession.CanClean);

    private bool Blocked => !CleanSession.IsElevated && (_category.NeedsAdmin || (HasFindings && !CanSelect));

    public string Badge => Blocked ? "Administrator" : _category.Safety switch { Safety.Review => "Review", Safety.Careful => "Check carefully", _ => "" };
    public string BadgeTip => Blocked ? "Restart Jettison as administrator (on Home) to clean this."
        : _category.Safety == Safety.Careful ? "Found by a best guess. Look at every item: nothing is selected for you."
        : "Normally fine to remove, but take a look first.";
    public Visibility BadgeVisibility => Ui.VisibleIf(Badge.Length > 0);

    public string Amount => !HasFindings ? (Blocked ? "Not scanned" : "Nothing found")
        : _category.Area == CleanArea.Registry ? Format.Count(_findings.Count, "entry", "entries")
        : DockerDisk is { } disk ? Format.Bytes(disk.FileSize)
        : Format.Bytes(_findings.Sum(f => f.Size));

    private DockerFinding? DockerDisk => _findings.OfType<DockerFinding>().FirstOrDefault(d => d.Kind == DockerKind.Disk);

    public string Detail
    {
        get
        {
            if (!HasFindings || _category.Area == CleanArea.Registry) return "";
            if (DockerDisk is not null) return "now";
            int files = _findings.Sum(f => f.Count);
            return _category.Area == CleanArea.Leftovers || _findings[0] is DockerFinding ? Format.Count(_findings.Count, "item") : Format.Count(files, "file");
        }
    }

    public Visibility DetailVisibility => Ui.VisibleIf(Detail.Length > 0);

    public string AccessibleName => $"{Name}, {Amount}";

    [ObservableProperty] public partial bool? IsChecked { get; set; }

    private bool? State()
    {
        var possible = _findings.Where(CleanSession.CanClean).ToList();
        int selected = possible.Count(f => f.Selected);
        return selected == 0 ? false : selected == possible.Count ? true : null;
    }

    public void Toggle()
    {
        bool on = State() != true;
        foreach (var f in _findings.Where(CleanSession.CanClean)) f.Selected = on;
        IsChecked = State();
        // Remember it for the next scan. Best guesses always start unselected.
        if (_category.Safety == Safety.Careful) return;
        App.Current.Settings.Categories[Id] = on;
        App.Current.SaveSettings();
    }
}

public sealed partial class AreaPage : Page
{
    private readonly CleanSession _session = App.Current.Session;
    private CleanArea _area;

    public AreaPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _area = (CleanArea)e.Parameter;
        (Header.Text, Intro.Text) = _area switch
        {
            CleanArea.Files => ("Junk files", "Files that Windows and your apps no longer need, or make again by themselves."),
            CleanArea.Leftovers => ("Leftovers", "Folders that seem to belong to programs you removed. There is no certain way to know this, so check them before you select them."),
            _ => ("Registry", "Entries that point to files or folders that do not exist. This tidies up; it does not make Windows faster."),
        };
        Bar.Scope = () => _session.Result?.In(_area) ?? [];
        _session.Changed += Show;
        Show();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _session.Changed -= Show;

    private void Show()
    {
        Bar.Refresh();
        bool scanned = _session.Result is not null && _session.State != SessionState.Scanning;
        EmptyState.Visibility = Ui.VisibleIf(!scanned);
        Groups.Visibility = Ui.VisibleIf(scanned);
        EmptyTitle.Text = _session.State == SessionState.Scanning ? "Scanning…" : "Not scanned yet";
        EmptyScan.Visibility = Ui.VisibleIf(!_session.IsBusy);
        if (!scanned) return;
        Groups.ItemsSource = Scanner.Categories.Where(c => c.Area == _area).GroupBy(c => c.Group)
            .Select(g => new CategoryGroup(g.Key, [.. g.Select(c => new CategoryItem(c, _session.Result!.In(c.Id)))])).ToList();
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await _session.ScanAsync();

    private void OnOpenCategory(object sender, RoutedEventArgs e) => App.Current.MainWindow!.OpenCategory((string)((Button)sender).Tag);

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var item = (CategoryItem)box.Tag;
        item.Toggle();
        box.IsChecked = item.IsChecked;   // the click itself already changed the box
        Bar.Refresh();
    }
}
