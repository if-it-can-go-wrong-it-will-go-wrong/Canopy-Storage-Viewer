using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private DiskNode? liveView;
    private long liveViewGeneration;
    private void RememberNavigation(DiskNode node, bool addHistory)
    {
        if (!addHistory || (historyPosition >= 0 && ReferenceEquals(history[historyPosition], node))) return;
        if (historyPosition + 1 < history.Count) history.RemoveRange(historyPosition + 1, history.Count - historyPosition - 1);
        history.Add(node); historyPosition = history.Count - 1;
    }
    private async Task NavigateLiveAsync(DiskNode node, bool addHistory)
    {
        if (scanner?.LiveRoot is not { } root || node.IsDeleted || !node.IsDirectory) return;
        var source = DiskScanner.FindNode(root, node.FullPath);
        if (source is null || source.IsDeleted) return;
        if (history.Count == 0) RememberNavigation(root, true);
        liveView = source; liveViewGeneration++;
        scanner.FocusOnPath(source.FullPath);
        Map.CancelPendingRender();
        current = node; HomePanel.Visibility = Visibility.Collapsed;
        AddressBox.Text = node.FullPath; ViewHeading.Text = node.Name;
        RememberLocation(node.FullPath); RememberNavigation(source, addHistory);
        SelectNode(node); previewRefreshRequested = true; nextPreviewAt = 0;
        await ShowProgressAsync(force: true);
    }
}
