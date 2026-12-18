using Jettison.App.Helpers;
using Jettison.App.Services;
using Jettison.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Jettison.App.Views;

/// <summary>The bar at the bottom of the pages with the user's own files: what is selected, and the button to move it.</summary>
public sealed partial class MoveBar : UserControl
{
    private DiskTool? _tool;

    public MoveBar() => InitializeComponent();

    public void Refresh(DiskTool tool, bool hasResult, string detail)
    {
        _tool = tool;
        Root.Visibility = Ui.VisibleIf(hasResult && !tool.IsBusy);
        Amount.Text = tool.Selected.Count == 0 ? "Nothing selected"
            : $"{Format.Count(tool.Selected.Count, "file")} selected · {Format.Bytes(tool.Selected.Sum(f => f.Size))}";
        Detail.Text = detail;
        MoveButton.IsEnabled = tool.Selected.Count > 0;
    }

    private async void OnMove(object sender, RoutedEventArgs e)
    {
        if (_tool is not null) await _tool.MoveSelectedAsync();
    }
}
