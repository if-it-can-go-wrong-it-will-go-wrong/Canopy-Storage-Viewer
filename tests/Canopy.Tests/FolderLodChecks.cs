using Canopy.Core;

internal static partial class Program
{
    private static void CheckFolderLod()
    {
        var root = new DiskNode { Name = @"C:\Lod", IsDirectory = true, EnumerationFinished = true };
        var tiny = new DiskNode { Name = "Tiny", Parent = root, IsDirectory = true, EnumerationFinished = true };
        var end = tiny;
        for (int depth = 0; depth < 8; depth++)
        {
            var next = new DiskNode { Name = "level-" + depth, Parent = end, IsDirectory = true, EnumerationFinished = true };
            end.Children = [next]; end = next;
        }
        end.Children = Enumerable.Range(0, 1100).Select(i => new DiskNode
        {
            Name = i + (i % 2 == 0 ? ".txt" : ".bin"), Parent = end, LogicalBytes = i < 1000 ? 1 : 0,
            AllocatedBytes = i < 1000 ? 2 : 0, FileCount = 1, EnumerationFinished = true
        }).ToArray();
        var big = new DiskNode { Name = "big.txt", Parent = root, LogicalBytes = 199000, AllocatedBytes = 398000, FileCount = 1 };
        root.Children = [big, tiny];
        foreach (var node in root.Walk().Reverse().Where(node => node.IsDirectory))
        {
            node.LogicalBytes = node.Children.Sum(child => child.LogicalBytes);
            node.AllocatedBytes = node.Children.Sum(child => child.AllocatedBytes);
            node.FileCount = node.Children.Sum(child => child.FileCount);
        }
        foreach (var metric in new[] { SizeMetric.Logical, SizeMetric.Allocated })
        foreach (var filter in new[] { new FilterSpec(), new FilterSpec { Include = "*.txt" } })
        {
            var index = ViewIndex.Build(root, metric, filter, default);
            var layout = TreemapLayout.Build(root, index, 100, 100, SortMode.SizeDescending, default,
                groupTinyFiles: true, collapseFolders: true);
            var block = layout.Tiles.Single(tile => tile.IsCollapsedFolder);
            Check(block.Node == tiny && block.Bytes == index.Weight(tiny) && block.GroupedFiles == index.Matches(tiny) && layout.Frames.Count == 2,
                $"LOD stops at a tiny folder before visiting eight nested levels, using exact {metric} totals and filtered file counts");
            Check(layout.Tiles.Sum(tile => tile.Bytes) == index.Weight(root) && Math.Abs(layout.Tiles.Sum(tile => tile.Bounds.Area) - 10000) < 1e-8,
                "collapsed folder weights and rectangle areas conserve the complete map");
            var frame = layout.Frames.Single(f => f.Node == tiny);
            var inherited = default(CushionSurface).AddRidge(frame.Bounds, .75);
            Check(block.Surface == inherited, "collapsed folders keep their inherited ridge and shade");
            var raster = CushionRenderer.Render(layout, 100, 100, [0x8E9BB2, 0x8E9BB2], true, default);
            var (left, top, right, bottom) = CushionRenderer.PixelBounds(block.Bounds, 100, 100);
            Check(raster.TileAtPixel.All(id => id >= 0) && (left == right || top == bottom ||
                Enumerable.Range(0, raster.Pixels.Length).Any(p => layout.Tiles[raster.TileAtPixel[p]].Node == tiny)),
                "a collapsed folder owns its visible pixels without leaving holes");
            var zoom = TreemapLayout.Build(tiny, index, 1200, 800, SortMode.SizeDescending, default,
                groupTinyFiles: true, collapseFolders: true);
            Check(zoom.Tiles.Count == end.Children.Count(child => index.Weight(child) > 0) && zoom.Tiles.All(tile => !tile.IsGroup),
                "entering a collapsed folder reveals its cached files at the new scale");
        }
        Check(root.FileCount == 1101 && end.Children.Length == 1100, "LOD leaves all scanned records and zero-length files in the source tree");

        var indexAll = ViewIndex.Build(root, SizeMetric.Logical, new(), default);
        var removed = end.Children[0]; DiskScanner.MarkDeleted(removed);
        var deleted = TreemapLayout.Build(root, indexAll, 100, 100, SortMode.SizeDescending, default,
            groupTinyFiles: true, collapseFolders: true);
        Check(deleted.Tiles.Any(tile => tile.Node == removed && !tile.IsGroup), "partial deletion keeps the removed file outside folder aggregates");

        // A dense folder can still contain a prominent file that must stay visible.
        big.LogicalBytes = 5000; root.LogicalBytes = 6000;
        var prominent = new DiskNode { Name = "prominent.bin", Parent = end, LogicalBytes = 900, FileCount = 1 };
        end.Children = [prominent, ..end.Children.Skip(900).Take(100)];
        foreach (var node in tiny.Walk().Reverse().Where(node => node.IsDirectory))
        { node.LogicalBytes = node.Children.Sum(child => child.LogicalBytes); node.FileCount = node.Children.Sum(child => child.FileCount); node.HasDeletedDescendants = false; }
        var detailed = TreemapLayout.Build(root, ViewIndex.Build(root, SizeMetric.Logical, new(), default), 100, 100, SortMode.SizeDescending,
            default, groupTinyFiles: true, collapseFolders: true);
        Check(detailed.Tiles.Any(tile => tile.Node == prominent && !tile.IsGroup), "a prominent file stays visible through deep directory chains");
    }
}
