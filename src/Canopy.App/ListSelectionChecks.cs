using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckListSelectionAsync(string png)
    {
        var originalResult = result;
        var originalFolder = current;
        var originalSelection = selected;
        var originalIssues = visibleIssues;
        long originalCount = visibleIssueCount;
        var runner = runScan;
        var root = new DiskNode { Name = @"C:\Canopy-selection-fixture", IsDirectory = true, EnumerationFinished = true,
            LogicalBytes = 600, AllocatedBytes = 600, FileCount = 3, DirectoryCount = 2 };
        var a = new DiskNode { Name = "A", Parent = root, IsDirectory = true, EnumerationFinished = true,
            LogicalBytes = 300, AllocatedBytes = 300, FileCount = 1 };
        var b = new DiskNode { Name = "B", Parent = root, IsDirectory = true, EnumerationFinished = true,
            LogicalBytes = 200, AllocatedBytes = 200, FileCount = 1 };
        var direct = new DiskNode { Name = "direct.bin", Parent = root, LogicalBytes = 100, AllocatedBytes = 100, FileCount = 1 };
        var first = new DiskNode { Name = "same.bin", Parent = a, LogicalBytes = 300, AllocatedBytes = 300, FileCount = 1 };
        var second = new DiskNode { Name = "same.bin", Parent = b, LogicalBytes = 200, AllocatedBytes = 200, FileCount = 1 };
        a.Children = [first]; b.Children = [second]; root.Children = [a, b, direct];
        try
        {
            runScan = (_, _, _, _) => throw new InvalidOperationException("Selecting a row started a scan.");
            result = new ScanResult { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.Zero };
            current = root; selected = null; viewIndex = null;
            await RefreshViewAsync(); RootVisual.UpdateLayout();
            int raster = Map.RasterRevision;
            foreach (var file in new[] { first, second, first, direct })
            {
                SelectNode(file.Parent);
                var row = LargestGrid.Items.Cast<FileRow>().Single(r => r.Node == file);
                ClickRow(LargestGrid, row);
                ExactSelection(file, "largest files");
            }
            var directRow = FilesGrid.Items.Cast<FileRow>().Single(r => r.Node == direct);
            SelectNode(root); ClickRow(FilesGrid, directRow);
            ExactSelection(direct, "folder contents");
            Expect(FilesGrid.SelectedItem == directRow, "The folder contents row lost its highlight on the first click.");
            // A second click on a file row still selects the file without navigation.
            await ClickFolderRowAsync(direct, 2); ExactSelection(direct, "repeated file click");
            // Keyboard selection uses the same exact-object behavior.
            LargestGrid.SelectedItem = LargestGrid.Items.Cast<FileRow>().Single(r => r.Node == first);
            ExactSelection(first, "keyboard selection");
            SelectNode(direct);
            visibleIssues = [new(first.FullPath, "Read failed (fixture)"), new(second.FullPath, "Read failed (fixture)"),
                new(a.FullPath, "Access denied (fixture)"), new(Path.Combine(a.FullPath, "missing.bin"), "Not found (fixture)")];
            visibleIssueCount = visibleIssues.Count; RefreshIssuesCaption(); ResultsTabs.SelectedItem = ErrorsTab;
            ClickRow(IssuesGrid, IssuesGrid.Items[0]); ExactSelection(first, "error row");
            SelectNode(root);
            ClickRow(IssuesGrid, IssuesGrid.Items[0]); ExactSelection(first, "repeated error row");
            IssuesGrid.SelectedItem = IssuesGrid.Items[1]; ExactSelection(second, "error keyboard selection");
            ClickRow(IssuesGrid, IssuesGrid.Items[2]);
            Expect(selected == a && current == root && Map.Root == root, "A folder error navigated instead of selecting its exact object.");
            ClickRow(IssuesGrid, IssuesGrid.Items[3]);
            Expect(selected is null && Map.SelectedNode is null && FilesGrid.SelectedItem is null && LargestGrid.SelectedItem is null &&
                StatusText.Text.Contains("missing.bin"), "A missing error object selected its parent or retained a stale file highlight.");
            Expect(Map.RasterRevision == raster, "Row selection rebuilt the map.");
            ResultsTabs.SelectedIndex = 0;
            ClickRow(LargestGrid, LargestGrid.Items.Cast<FileRow>().Single(r => r.Node == direct));
            ExactSelection(direct, "return from errors");
            RootVisual.UpdateLayout(); SaveVisual(RootVisual, png + ".selection.png", 1460, 940);

            void ExactSelection(DiskNode file, string context)
            {
                Expect(selected?.Identity == file && Map.SelectedNode?.Identity == file && DetailPath.Text == file.FullPath &&
                    LargestGrid.SelectedItem is FileRow chosen && chosen.Node.Identity == file && current == root && Map.Root == root,
                    $"{context}: first click did not select and synchronize the exact file, or navigated into its folder.");
            }
        }
        finally
        {
            runScan = runner; result = originalResult; current = originalFolder; selected = originalSelection; viewIndex = null;
            visibleIssues = originalIssues; visibleIssueCount = originalCount; RefreshIssuesCaption(); ResultsTabs.SelectedIndex = 0;
            await RefreshViewAsync();
        }

        void ClickRow(DataGrid grid, object item)
        {
            RootVisual.UpdateLayout(); grid.ScrollIntoView(item); RootVisual.UpdateLayout();
            var row = grid.ItemContainerGenerator.ContainerFromItem(item) as DataGridRow;
            Expect(row is not null, "Selection fixture row was not realized.");
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            row!.RaiseEvent(click);
            Expect(row.IsSelected && ReferenceEquals(grid.SelectedItem, item),
                $"{grid.Name}: clicked row is not highlighted. Item={item}, selected item={grid.SelectedItem}, detail={selected?.FullPath}, handled={click.Handled}, source={click.OriginalSource?.GetType().Name}.");
        }
    }
}
