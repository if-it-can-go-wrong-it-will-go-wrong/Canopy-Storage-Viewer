using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private Func<string, string, bool, Task> renameItem = (path, destination, directory) => Task.Run(() =>
    { if (directory) Directory.Move(path, destination); else File.Move(path, destination); });

    private ScanResult? FileActionScan()
    {
        if (folderRefreshCts is not null) return null;
        if (!scanning) return result;
        if (scanner?.LiveRoot is not { } root) return null;
        return new ScanResult { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = scanner.Progress.Elapsed,
            HasDeletedItems = root.HasDeletedDescendants };
    }
    private bool IsCurrentActionScan(ScanResult scanned) => ReferenceEquals(result?.Root, scanned.Root) ||
        ReferenceEquals(scanner?.LiveRoot, scanned.Root);
    private void RefreshFileRows()
    {
        syncing = true;
        try
        {
            if (FilesGrid.ItemsSource is IEnumerable<FileRow> rows) foreach (var row in rows) row.Refresh();
            if (LargestGrid.ItemsSource is IEnumerable<FileRow> largest) foreach (var row in largest) row.Refresh();
            FilesGrid.Items.Refresh(); LargestGrid.Items.Refresh();
        }
        finally { syncing = false; }
    }
    private async Task RenameAndKeepMapAsync(DiskNode node, ScanResult scanned, string name)
    {
        var engine = ReferenceEquals(scanner?.LiveRoot, scanned.Root) ? scanner : null;
        var source = DiskScanner.FindNode(scanned.Root, node.FullPath) ?? throw new IOException(UiText.T("Об’єкт більше не доступний у поточному скануванні."));
        string path = node.FullPath, destination = Path.Combine(Path.GetDirectoryName(path)!, name);
        using var pause = engine?.PauseForMutation();
        await renameItem(path, destination, node.IsDirectory);
        if (engine is not null) await Task.Run(() => engine.RenameKnownNode(source, name));
        else { source.Name = name; SystemFiles.Reclassify(source); }
        node.Name = name;
        SystemFiles.Reclassify(node);
        if (!IsCurrentActionScan(scanned)) return;
        RefreshFileRows();
        if (current is not null) { AddressBox.Text = current.FullPath; RememberLocation(current.FullPath); }
        if (scanning)
        {
            previewRefreshRequested = true;
            SelectNode(node); Map.RefreshOverlay();
        }
        else
        {
            volumeCategoryScan = null; UpdateVolumeUsage();
            viewIndex = null; await RefreshViewAsync(); SelectNode(source);
        }
        StatusText.Text = UiText.T("Перейменовано без повторного сканування.");
    }
}
