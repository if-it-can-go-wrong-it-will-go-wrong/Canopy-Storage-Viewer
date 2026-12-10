using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private string? lastClickedFile;
    private bool selectingFromClick;
    private void SelectFromMapClick(DiskNode? node)
    {
        var folder = Map.FolderInView(node) ?? (node?.IsDirectory == false ? Map.Root : null);
        var target = node;
        // Keep selecting files while the selection stays within the highlighted group,
        // including shared source nodes from successive live-preview frames.
        var selectedFolder = Map.FolderInView(selected) ?? selected?.Parent;
        if (node is { IsDeleted: false } && folder is not null && selected?.Identity != folder.Identity && selectedFolder?.Identity != folder.Identity)
            target = folder;
        selectingFromClick = true;
        try { SelectNode(target); }
        finally { selectingFromClick = false; }
        lastClickedFile = node?.FullPath;
    }
    private async void Files_LeftClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is not FileRow row) return;
        e.Handled = true; grid.Focus();
        await ClickFolderRowAsync(row.Node, e.ClickCount);
    }
    private async Task ClickFolderRowAsync(DiskNode node, int clickCount)
    {
        // Rows already identify an exact object. Folder-first selection belongs
        // only to the map, where a click can identify a whole visual group.
        SelectNode(node);
        if (node.IsDirectory && clickCount == 2) await EnterAsync(node);
    }
}
