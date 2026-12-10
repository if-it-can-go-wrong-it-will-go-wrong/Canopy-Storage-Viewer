using Canopy.Core;

internal static partial class Program
{
    private static async Task CheckMemoryAndRecycleAsync(string fixture)
    {
        var root = new DiskNode { Name = @"C:\", IsDirectory = true, EnumerationFinished = true };
        var bin = new DiskNode { Name = "$Recycle.Bin", Parent = root, IsDirectory = true, EnumerationFinished = true };
        var normal = new DiskNode { Name = "Project", Parent = root, IsDirectory = true, EnumerationFinished = true };
        var ordinary = new DiskNode { Name = "$Recycle.Bin", Parent = normal, IsDirectory = true };
        var file = new DiskNode { Name = "$R123.zip", Parent = bin, LogicalBytes = 100, FileCount = 1, Attributes = FileAttributes.System };
        root.Children = [bin, normal]; bin.Children = [file]; normal.Children = [ordinary];
        SystemFiles.Reclassify(root);
        Check(bin.IsRecycleBin && file.IsRecycleBin && !ordinary.IsRecycleBin && FileKinds.Category(file) == RecycleBinFiles.Category,
            "Recycle bin inherits its category, overrides extension/System, and ignores ordinary nested names");
        var direct = new DiskNode { Name = @"D:\$Recycle.Bin\S-1-test", IsDirectory = true };
        SystemFiles.Initialize(direct); Check(direct.IsRecycleBin, "Direct scans inside a recycle bin retain its category");
        var bounds = new MapRect(0, 0, 50, 30);
        var relief = new CushionSurface().AddRidge(new(0, 0, 100, 60), 1).AddRidge(bounds, .75);
        var binLayout = new MapLayout([new MapTile(file, bounds, 1, false, 100, relief, .75)], []);
        var plain = new DiskNode { Name = "ordinary.zip", LogicalBytes = 100, FileCount = 1 };
        var plainLayout = new MapLayout([new MapTile(plain, bounds, 1, false, 100, relief, .75)], []);
        foreach (bool light in new[] { false, true })
        {
            var binPixels = CushionRenderer.Render(binLayout, 50, 30, [0x77808Bu], true, default, localContrast: .65, lightTheme: light);
            var ordinaryPixels = CushionRenderer.Render(plainLayout, 50, 30, [0x77808Bu], true, default, localContrast: .65, lightTheme: light);
            Check(binPixels.Pixels.Distinct().Count() > 32 && binPixels.TileAtPixel.SequenceEqual(ordinaryPixels.TileAtPixel),
                "Recycle bin retains file gradients and pixel ownership in " + (light ? "light" : "dark") + " theme");
            var untouched = Enumerable.Range(0, binPixels.Pixels.Length).Where(i => (i % 50 + i / 50) % 10 >= 2);
            Check(untouched.All(i => binPixels.Pixels[i] == ordinaryPixels.Pixels[i]) && !binPixels.Pixels.SequenceEqual(ordinaryPixels.Pixels),
                "Recycle hatch overlays ordinary cushion lighting without flattening the material in " + (light ? "light" : "dark") + " theme");
            var unhatched = CushionRenderer.Render(binLayout, 50, 30, [0x77808Bu], true, default, localContrast: .65,
                lightTheme: light, hatchRecycleBin: false);
            Check(unhatched.Pixels.SequenceEqual(ordinaryPixels.Pixels) && unhatched.TileAtPixel.SequenceEqual(binPixels.TileAtPixel),
                "Screen-space hatching receives the original file gradients and hit map");
        }
        var tree = new DiskNode { Name = @"C:\PixelFixture", IsDirectory = true, EnumerationFinished = true };
        tree.Children = Enumerable.Range(0, 12000).Select(i => new DiskNode { Name = i + ".bin", Parent = tree, LogicalBytes = i + 1, FileCount = 1, EnumerationFinished = true }).ToArray();
        tree.LogicalBytes = tree.Children.Sum(n => n.LogicalBytes); tree.FileCount = tree.Children.Length;
        var index = ViewIndex.Build(tree, SizeMetric.Logical, new(), default);
        foreach (var sort in new[] { SortMode.SizeDescending, SortMode.SizeAscending, SortMode.Name })
        {
            var complete = TreemapLayout.Build(tree, index, 140, 80, sort, default);
            var compact = TreemapLayout.Build(tree, index, 140, 80, sort, default, pixelVisibleOnly: true);
            uint Color(DiskNode n) => (uint)(int.Parse(Path.GetFileNameWithoutExtension(n.Name)) * 577) & 0xFFFFFF;
            var a = CushionRenderer.Render(complete, 140, 80, complete.Tiles.Select(t => Color(t.Node)).ToArray(), true, default, localContrast: .65);
            var b = CushionRenderer.Render(compact, 140, 80, compact.Tiles.Select(t => Color(t.Node)).ToArray(), true, default, localContrast: .65);
            Check(a.Pixels.SequenceEqual(b.Pixels) && compact.Tiles.Count == b.VisibleFiles && compact.Tiles.Count < complete.Tiles.Count,
                $"Pixel-only geometry preserves every visible pixel: {sort}");
            Check(a.TileAtPixel.Select(id => id < 0 ? null : complete.Tiles[id].Node).SequenceEqual(b.TileAtPixel.Select(id => id < 0 ? null : compact.Tiles[id].Node)),
                $"Pixel-only geometry preserves file hit targets: {sort}");
        }
        var limited = await new DiskScanner { MetadataBudgetBytes = 512 }.ScanAsync(fixture, 2, default);
        Check(limited.MemoryLimited && limited.Cancelled && limited.IssueCount > 0 && limited.Issues.Any(i => i.Message.Contains("пам’яті")),
            "Memory guard returns an explicit partial result with an actionable error");
        Check(MemoryPolicy.MetadataBudget(4L * 1024 * 1024 * 1024) < MemoryPolicy.MetadataBudget(16L * 1024 * 1024 * 1024),
            "Metadata budget scales down on low-memory systems");
        var grouped = Statistics.Collect(tree, index, default, groupExtensions: false);
        var largestSizes = Enumerable.Range(11901, 100).Reverse().Select(i => (long)i);
        Check(grouped.Types.Count <= FileKinds.Groups.Length && grouped.Types.Sum(t => t.Bytes) == tree.LogicalBytes &&
            grouped.Largest.Select(n => n.LogicalBytes).SequenceEqual(largestSizes) &&
            Statistics.Largest(tree, index, default).Select(n => n.LogicalBytes).SequenceEqual(largestSizes),
            "Category-only statistics preserve totals and both finished lists keep exactly the 100 largest files");
    }
}
