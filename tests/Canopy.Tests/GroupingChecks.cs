using Canopy.Core;

internal static partial class Program
{
    private static void CheckFolderGrouping()
    {
        var root = new DiskNode { Name = "groups", IsDirectory = true, EnumerationFinished = true };
        DiskNode Folder(DiskNode parent, string name)
        {
            var n = new DiskNode { Name = name, Parent = parent, IsDirectory = true, EnumerationFinished = true };
            parent.Children = [..parent.Children, n]; return n;
        }
        for (int p = 0; p < 4; p++)
        {
            var project = Folder(root, $"project-{p}");
            for (int d = 0; d < 3; d++)
            {
                var folder = Folder(project, $"child-{d}");
                folder.Children = Enumerable.Range(0, 80).Select(i => new DiskNode
                { Name = $"file-{i}", Parent = folder, LogicalBytes = 10 + i % 7, FileCount = 1 }).ToArray();
            }
        }
        foreach (var node in root.Walk().Reverse().Where(n => n.IsDirectory))
        { node.LogicalBytes = node.Children.Sum(n => n.LogicalBytes); node.FileCount = node.Children.Sum(n => n.FileCount); }
        var index = ViewIndex.Build(root, SizeMetric.Logical, new(), default);
        foreach (var (width, height) in new[] { (640, 480), (480, 640) })
        {
            string mode = $"Rectangular {width}x{height}";
            var layout = TreemapLayout.Build(root, index, width, height, SortMode.SizeDescending, default);
            var frames = layout.Frames.ToDictionary(f => f.Node);
            Check(layout.Tiles.Count == 960 && layout.Tiles.All(t => !t.IsGroup), $"{mode}: all small files remain individual tiles");
            Check(Math.Abs(layout.Tiles.Sum(t => t.Bounds.Area) - width * height) < 1e-6 &&
                layout.Tiles.All(t => Math.Abs(t.Bounds.Area / (width * height) - t.Bytes / (double)root.LogicalBytes) < 1e-10),
                $"{mode}: all sizes stay proportional with no folder insets");
            bool contained = true, ridgesMatch = true;
            foreach (var tile in layout.Tiles)
            {
                double x = tile.Bounds.X + tile.Bounds.Width * .31, y = tile.Bounds.Y + tile.Bounds.Height * .67;
                double nx = 0, ny = 0;
                for (var node = tile.Node; node.Parent is not null; node = node.Parent)
                {
                    var rect = ReferenceEquals(node, tile.Node) ? tile.Bounds : frames[node].Bounds;
                    int depth = ReferenceEquals(node, tile.Node) ? tile.Depth : frames[node].Depth;
                    var parent = frames[node.Parent].Bounds;
                    contained &= rect.X >= parent.X - 1e-9 && rect.Y >= parent.Y - 1e-9 &&
                        rect.X + rect.Width <= parent.X + parent.Width + 1e-9 && rect.Y + rect.Height <= parent.Y + parent.Height + 1e-9;
                    double h = Math.Pow(.75, depth);
                    nx += 4 * h * (2 * (x - rect.X) / rect.Width - 1);
                    ny += 4 * h * (2 * (y - rect.Y) / rect.Height - 1);
                }
                var actual = tile.Surface.NormalAt(x, y);
                ridgesMatch &= Math.Abs(actual.X - nx) < 1e-8 && Math.Abs(actual.Y - ny) < 1e-8;
            }
            Check(contained && ridgesMatch, $"{mode}: folder containment and summed ancestor ridge derivatives match independently");
            bool rowsAligned = true;
            var tileRects = layout.Tiles.ToDictionary(t => t.Node, t => t.Bounds);
            foreach (var parent in layout.Frames)
            {
                bool vertical = parent.Bounds.Width >= parent.Bounds.Height;
                var boxes = parent.Node.Children.Select(n => n.IsDirectory ? frames[n].Bounds : tileRects[n]);
                foreach (var row in boxes.GroupBy(b => vertical ? b.X : b.Y))
                {
                    var sorted = row.OrderBy(b => vertical ? b.Y : b.X).ToArray();
                    double origin = vertical ? parent.Bounds.Y : parent.Bounds.X;
                    double span = vertical ? parent.Bounds.Height : parent.Bounds.Width;
                    rowsAligned &= Math.Abs((vertical ? sorted[0].Y : sorted[0].X) - origin) < 1e-8 &&
                        Math.Abs(row.Sum(b => vertical ? b.Height : b.Width) - span) < 1e-8 &&
                        row.All(b => Math.Abs((vertical ? b.Width : b.Height) - (vertical ? sorted[0].Width : sorted[0].Height)) < 1e-8);
                }
            }
            var ratios = layout.Tiles.Select(t => Math.Max(t.Bounds.Width / t.Bounds.Height, t.Bounds.Height / t.Bounds.Width)).Order().ToArray();
            Check(rowsAligned && ratios[ratios.Length / 2] is > 1.8 and < 3.5, $"{mode}: elongated sibling rows keep one direction throughout each folder");
            var colors = Enumerable.Repeat(0xB8BDC5u, layout.Tiles.Count).ToArray();
            var full = CushionRenderer.Render(layout, width, height, colors, true, default, shadowDetail: CushionRenderer.FolderShadowDetail, gamma: 2, whiteHighlights: true);
            var visible = TreemapLayout.Build(root, index, width, height, SortMode.SizeDescending, default, pixelVisibleOnly: true);
            var compact = CushionRenderer.Render(visible, width, height, Enumerable.Repeat(0xB8BDC5u, visible.Tiles.Count).ToArray(), true, default,
                shadowDetail: CushionRenderer.FolderShadowDetail, gamma: 2, whiteHighlights: true);
            Check(full.TileAtPixel.All(id => id >= 0) && full.Pixels.SequenceEqual(compact.Pixels), $"{mode}: pixel pruning preserves the full map with no empty seams");
            Check(Enumerable.Range(0, full.Pixels.Length).Where(p => p % 251 == 0).All(p =>
                ReferenceEquals(layout.Tiles[full.TileAtPixel[p]].Node, visible.Tiles[compact.TileAtPixel[p]].Node)), $"{mode}: rendered groups preserve exact file hit ownership");
        }

        // The old local recovery clamped this parent normal to length two and added
        // a fixed-height file pillow. That erased folder structure at deep levels.
        var parentSlope = new CushionSurface(0, 0, 9, -9);
        var box = new MapRect(0, 0, 80, 80);
        var leaf = new MapTile(new DiskNode { Name = "leaf", Parent = root }, box, 6, false, 1,
            parentSlope.AddRidge(box, .15), .15);
        Check(CushionRenderer.FileDetailSurface(leaf, .5) == leaf.Surface, "50 percent file detail preserves the original inherited surface exactly");
        bool preserved = true, depthDecay = true;
        foreach (double strength in new[] { 0d, .5, 1d })
        {
            var surface = CushionRenderer.FileDetailSurface(leaf, strength);
            var center = surface.NormalAt(40, 40);
            var edge = surface.NormalAt(40, 0);
            preserved &= Math.Abs(center.X + 9) < 1e-10 && Math.Abs(center.Y - 9) < 1e-10 && Math.Abs(edge.X + 9) < 1e-10 &&
                Math.Abs(edge.Y - (9 - .6 * (.5 + strength))) < 1e-10;
            var deeper = leaf with { Surface = parentSlope.AddRidge(box, .015), RidgeHeight = .015 };
            var deepEdge = CushionRenderer.FileDetailSurface(deeper, strength).NormalAt(40, 0);
            depthDecay &= Math.Abs((9 - edge.Y) / (9 - deepEdge.Y) - 10) < 1e-8;
        }
        Check(preserved, "file detail never clamps or replaces the shared parent slope, including in dark corners");
        Check(depthDecay, "file detail retains depth attenuation instead of inserting constant-height highlights");

        var adjacent = leaf with { Bounds = new MapRect(80, 0, 80, 80) };
        var pair = new MapLayout([leaf, adjacent], []);
        uint[] palette = [0xB8BDC5, 0xB8BDC5];
        var classic = CushionRenderer.Render(pair, 160, 80, palette, true, default);
        var light = CushionRenderer.Render(pair, 160, 80, palette, true, default, lightTheme: true);
        Check(classic.TileAtPixel.SequenceEqual(light.TileAtPixel), "both themes keep the same folder and file selection");
        var bordered = CushionRenderer.Render(pair, 160, 80, palette, false, default, tileBorders: true);
        int unchanged = unchecked((int)0xFFB8BDC5);
        Check(bordered.Pixels.Count(p => p != unchanged) == 80 && Enumerable.Range(0, 80).All(y =>
            bordered.Pixels[y * 160 + 79] != unchanged && bordered.Pixels[y * 160 + 78] == unchanged && bordered.Pixels[y * 160 + 80] == unchanged),
            "optional shared borders remain exactly one physical pixel, with no gaps");
        Check(bordered.TileAtPixel.SequenceEqual(classic.TileAtPixel), "optional borders preserve file ownership");
    }
}
