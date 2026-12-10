using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckDeletionWithoutRescanAsync(string png)
    {
        var scanned = result!; var index = viewIndex; var geometry = Map.CurrentLayout;
        int revision = Map.RasterRevision, scans = 0;
        long total = scanned.Root.LogicalBytes;
        var originalRecycle = recycleItem; var originalRunner = runScan; var originalSelection = selected;
        var originalTheme = settings.Theme; bool hadDeletedItems = scanned.HasDeletedItems;
        var leaf = geometry.Tiles.First(t => !t.IsGroup && !t.Node.IsDeleted && t.Bounds.Width > 40 && t.Bounds.Height > 35 && t.Node.Parent is not null);
        var folder = geometry.Frames.First(f => f.Node.Parent is not null && f.Node.FileCount is > 1 and < 1000 && !f.Node.IsDeleted);
        var affected = leaf.Node.Walk().Concat(folder.Node.Walk()).Distinct().ToDictionary(n => n, n => n.IsDeleted);
        var ancestors = new Dictionary<DiskNode, bool>();
        foreach (var node in new[] { leaf.Node, folder.Node })
            for (var ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
                ancestors.TryAdd(ancestor, ancestor.HasDeletedDescendants);
        try
        {
            var fileTarget = MutationTarget.Capture(leaf.Node, scanned);
            var folderTarget = MutationTarget.Capture(folder.Node, scanned);
            runScan = (_, _, _, _) => { scans++; return Task.FromResult(scanned); };
            recycleItem = _ => Task.FromCanceled(new CancellationToken(true));
            try { await DeleteAndKeepMapAsync(leaf.Node, scanned, fileTarget); throw new InvalidOperationException("Cancellation was swallowed."); }
            catch (OperationCanceledException) { }
            Expect(!leaf.Node.IsDeleted && !scanned.HasDeletedItems, "Cancelled deletion marked a file as deleted.");
            recycleItem = _ => Task.FromException(new IOException("Synthetic deletion failure"));
            try { await DeleteAndKeepMapAsync(leaf.Node, scanned, fileTarget); throw new InvalidOperationException("Failure was swallowed."); }
            catch (IOException) { }
            Expect(!leaf.Node.IsDeleted, "Failed deletion marked a file as deleted.");
            recycleItem = _ => Task.CompletedTask; // No Windows operation or real file deletion.
            SelectNode(leaf.Node); await DeleteAndKeepMapAsync(leaf.Node, scanned, fileTarget);
            Expect(scans == 0 && ReferenceEquals(result, scanned) && ReferenceEquals(viewIndex, index) && ReferenceEquals(Map.CurrentLayout, geometry) && Map.RasterRevision == revision && scanned.Root.LogicalBytes == total,
                "Deletion restarted scanning, changed geometry, or recomputed historic sizes.");
            Expect(leaf.Node.IsDeleted && scanned.HasDeletedItems && !ActionPanel.IsEnabled && !AskAiButton.IsEnabled && DetailWarning.Text.Contains("Видалено"),
                "Deleted file remained active or had no explicit status.");
            await DeleteAndKeepMapAsync(folder.Node, scanned, folderTarget);
            Expect(folder.Node.Walk().All(n => n.IsDeleted) && scans == 0, "Deleted folder did not disable every descendant.");
            foreach (string theme in new[] { "light", "dark" })
            {
                await ChangeThemeAsync(theme);
                Map.HoverAt(new Point(leaf.Bounds.X + leaf.Bounds.Width / 2, leaf.Bounds.Y + leaf.Bounds.Height / 2));
                SaveVisual(Map, png + ".deleted-" + theme + ".png", (int)Map.ActualWidth, (int)Map.ActualHeight);
            }
        }
        finally
        {
            foreach (var (node, deleted) in affected) node.IsDeleted = deleted;
            foreach (var (node, deleted) in ancestors) node.HasDeletedDescendants = deleted;
            scanned.HasDeletedItems = hadDeletedItems; recycleItem = originalRecycle; runScan = originalRunner;
            Map.HoverAt(new Point(-1, -1)); await ChangeThemeAsync(originalTheme ?? "auto");
            Map.RefreshDeleted(); FilesGrid.Items.Refresh(); LargestGrid.Items.Refresh(); SelectNode(originalSelection); UpdateSummary(); SetStatus();
        }
    }
}
