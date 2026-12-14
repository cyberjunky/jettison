using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Jettison.App.Views;

/// <summary>The bar at the bottom of the pages with findings: what is selected on this page, and the button to clean it.</summary>
public sealed partial class SelectionBar : UserControl
{
    private readonly CleanSession _session = App.Current.Session;

    public SelectionBar() => InitializeComponent();

    /// <summary>The findings that this page is about.</summary>
    public Func<IEnumerable<Finding>> Scope { get; set; } = () => [];

    public void Refresh()
    {
        Root.Visibility = Ui.VisibleIf(_session.State == SessionState.Ready);
        var all = Scope().ToList();
        var selected = all.Where(f => f.Selected).ToList();
        long size = selected.Sum(f => f.Size);
        Amount.Text = selected.Count == 0 ? "Nothing selected"
            : $"{Format.Count(selected.Count, "item")} selected" + (size > 0 ? $" · {Format.Bytes(size)}" : "");
        var waiting = selected.Where(f => _session.WaitsFor(f) is not null).ToList();
        Detail.Text = waiting.Count == 0 ? $"of {Format.Count(all.Count, "item")} on this page"
            : $"{Format.Bytes(waiting.Sum(f => f.Size))} of this waits until you close {ProgramNames.Join(waiting.Select(f => _session.WaitsFor(f)!))}";
        CleanButton.IsEnabled = selected.Count > 0;
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await _session.ScanAsync();

    private async void OnClean(object sender, RoutedEventArgs e) => await _session.CleanAsync(Scope().Where(f => f.Selected).ToList());
}
