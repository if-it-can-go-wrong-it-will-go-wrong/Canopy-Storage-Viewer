using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private Func<MutationTarget, Task> recycleItem = ShellActions.RecycleAsync;

    private async Task DeleteAndKeepMapAsync(DiskNode node, ScanResult scanned, MutationTarget target)
    {
        var engine = ReferenceEquals(scanner?.LiveRoot, scanned.Root) ? scanner : null;
        var source = DiskScanner.FindNode(scanned.Root, node.FullPath) ?? node;
        using var pause = engine?.PauseForMutation();
        // Mark only successful operations. Cancelled/failed Windows operations keep their state.
        await recycleItem(target);
        if (engine is not null) await Task.Run(() => engine.DeleteKnownNode(source));
        else DiskScanner.MarkDeleted(source);
        DiskScanner.MarkDeleted(node);
        scanned.HasDeletedItems = true;
        if (!IsCurrentActionScan(scanned)) return;
        if (result is not null) result.HasDeletedItems = true;
        previewRefreshRequested = true;
        Map.RefreshDeleted(); Map.RefreshOverlay();
        RefreshFileRows();
        SelectNode(selected ?? node); UpdateSummary(); SetStatus();
        if (current is not null)
        {
            var surviving = current;
            while (surviving.IsDeleted && surviving.Parent is not null) surviving = surviving.Parent;
            RememberLocation(surviving.FullPath);
        }
    }

    private void ShowDeletionNotice()
    {
        if (result?.HasDeletedItems != true) return;
        SummaryWarning.Visibility = Visibility.Visible;
        LogicalHint.Text = AllocatedHint.Text = UiText.T("Є видалені об’єкти • розміри на момент сканування");
    }
}
