using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private static async Task CheckFolderLodNavigationAsync()
    {
        var root = new DiskNode { Name = @"C:\Lod", IsDirectory = true, EnumerationFinished = true, LogicalBytes = 1000000, FileCount = 1001 };
        var folder = new DiskNode { Name = "Tiny", Parent = root, IsDirectory = true, EnumerationFinished = true, LogicalBytes = 1000, FileCount = 1000 };
        folder.Children = Enumerable.Range(0, 1000).Select(i => new DiskNode
            { Name = $"file-{i}.bin", Parent = folder, LogicalBytes = 1, FileCount = 1 }).ToArray();
        root.Children = [new DiskNode { Name = "large.bin", Parent = root, LogicalBytes = 999000, FileCount = 1 }, folder];
        var index = ViewIndex.Build(root, SizeMetric.Logical, new(), default);
        var map = new TreemapControl(); var size = new Size(1000, 600);
        map.Measure(size); map.Arrange(new Rect(size)); map.UpdateLayout();
        await map.SetAsync(root, index, new AppSettings(), default);
        var block = map.CurrentLayout.Tiles.Single(tile => tile.IsCollapsedFolder);
        var point = new Point(block.Bounds.X + block.Bounds.Width / 2, block.Bounds.Y + block.Bounds.Height / 2);
        DiskNode? selectedFolder = null, enteredFolder = null;
        map.Selected += node => selectedFolder = node;
        map.EnterNode += async node => { enteredFolder = node; await map.SetAsync(node, index, new AppSettings(), default); };
        map.HoverAt(point);
        Expect(map.HoveredGroup is { IsCollapsedFolder: true, GroupedFiles: 1000 },
            "Collapsed folder hover did not expose its exact file count.");
        await map.ClickAtAsync(point);
        Expect(selectedFolder == folder && map.Root == root, "The first collapsed-folder click did not select its own details.");
        map.ClearHover();
        var before = Capture(); int revision = map.RasterRevision;
        DiskScanner.MarkDeleted(folder.Children[0]); map.RefreshDeleted();
        var after = Capture();
        Expect(before.Zip(after).Any(pair => pair.First != pair.Second) && map.RasterRevision == revision,
            "Deletion inside a collapsed folder did not mark its existing block.");
        folder.Children[0].IsDeleted = false; folder.HasDeletedDescendants = root.HasDeletedDescendants = false;
        map.RefreshDeleted();
        await map.ClickAtAsync(point, 2);
        Expect(enteredFolder == folder && map.Root == folder && map.CurrentLayout.Tiles.Count == 1000 && map.CurrentLayout.Tiles.All(tile => !tile.IsGroup),
            "Double-clicking a collapsed folder did not reveal its cached files.");

        int[] Capture()
        {
            var image = new RenderTargetBitmap(1000, 600, 96, 96, PixelFormats.Pbgra32);
            image.Render(map); var pixels = new int[1000 * 600]; image.CopyPixels(pixels, 1000 * 4, 0); return pixels;
        }
    }
}
