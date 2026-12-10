using System.Diagnostics;
using System.Text.Json;
using Canopy.Core;

internal static partial class Program
{
    private static void CheckCushionsAndLargeMaps(string workspace)
    {
        CheckFolderGrouping();
        CheckTinyFileGroups();
        CheckFolderLod();
        CheckGamma();
        const int width = 1200, height = 700, groups = 120, perGroup = 1000;
        var root = new DiskNode { Name = "test", IsDirectory = true, EnumerationFinished = true };
        var folders = new List<DiskNode>();
        for (int d = 0; d < groups; d++)
        {
            var folder = new DiskNode { Name = $"folder-{d}", Parent = root, IsDirectory = true, EnumerationFinished = true };
            folder.Children = Enumerable.Range(0, perGroup).Select(i => new DiskNode
            { Name = $"file-{i}.bin", Parent = folder, LogicalBytes = 1 + i % 97, FileCount = 1 }).ToArray();
            folder.LogicalBytes = folder.Children.Sum(n => n.LogicalBytes); folder.FileCount = perGroup;
            folders.Add(folder);
        }
        var deep = new DiskNode { Name = "deep", Parent = root, IsDirectory = true, EnumerationFinished = true, LogicalBytes = 60, FileCount = 3 };
        folders.Add(deep);
        var end = deep;
        for (int level = 0; level < 96; level++)
        {
            var child = new DiskNode { Name = "nested", Parent = end, IsDirectory = true, EnumerationFinished = true, LogicalBytes = 60, FileCount = 3 };
            end.Children = [child]; end = child;
        }
        end.Children = Enumerable.Range(1, 3).Select(i => new DiskNode { Name = $"leaf-{i}", Parent = end, LogicalBytes = i * 10, FileCount = 1 }).ToArray();
        root.Children = folders.ToArray(); root.LogicalBytes = folders.Sum(n => n.LogicalBytes); root.FileCount = groups * perGroup + 3;
        var index = ViewIndex.Build(root, SizeMetric.Logical, new(), CancellationToken.None);
        var watch = Stopwatch.StartNew();
        var layout = TreemapLayout.Build(root, index, width, height, SortMode.SizeDescending, CancellationToken.None);
        double layoutMs = watch.Elapsed.TotalMilliseconds;
        Check(layout.Tiles.Count == 120003 && layout.Tiles.All(t => !t.IsGroup && !t.Node.IsDirectory), "120,003 positive files retained; no 40k cap or collapsed folders");
        Check(layout.Tiles.Max(t => t.Depth) == 98 && end.Children.All(n => layout.Tiles.Any(t => ReferenceEquals(t.Node, n))), "all files below 96 nested folders retained");
        Check(layout.Tiles.Select(t => t.Node).Distinct().Count() == 120003, "each file has exactly one tile");
        Check(Math.Abs(layout.Tiles.Sum(t => t.Bounds.Area) - width * height) < .0001, "nested file areas fill the entire map without margins");
        var frames = layout.Frames.ToDictionary(f => f.Node);
        double maxNormalError = 0;
        foreach (var tile in layout.Tiles.Where(t => t.Depth < 4).Take(200))
        {
            // Independent derivative of the sum of the ancestor parabolas, evaluated off-center.
            double x = tile.Bounds.X + tile.Bounds.Width * .37, y = tile.Bounds.Y + tile.Bounds.Height * .63;
            double expectedX = 0, expectedY = 0;
            var node = tile.Node;
            while (node.Parent is not null)
            {
                var rect = ReferenceEquals(node, tile.Node) ? tile.Bounds : frames[node].Bounds;
                int depth = ReferenceEquals(node, tile.Node) ? tile.Depth : frames[node].Depth;
                double h = Math.Pow(.75, depth);
                expectedX += -4 * h * ((rect.X + rect.Width - x) - (x - rect.X)) / rect.Width;
                expectedY += -4 * h * ((rect.Y + rect.Height - y) - (y - rect.Y)) / rect.Height;
                node = node.Parent;
            }
            var actual = tile.Surface.NormalAt(x, y);
            maxNormalError = Math.Max(maxNormalError, Math.Max(Math.Abs(actual.X - expectedX), Math.Abs(actual.Y - expectedY)));
        }
        Check(maxNormalError < 1e-8, "leaf shading inherits the sum of all ancestor surfaces (paper equations 1–5)");
        var sample = layout.Tiles.First(t => t.Depth == 2);
        var sampleCenter = sample.Surface.NormalAt(sample.Bounds.X + sample.Bounds.Width / 2, sample.Bounds.Y + sample.Bounds.Height / 2);
        Check(Math.Abs(sampleCenter.X) + Math.Abs(sampleCenter.Y) > .01, "file centers retain folder slope instead of restarting an independent gradient");
        var colors = Enumerable.Repeat(0xB8BDC5u, layout.Tiles.Count).ToArray();
        watch.Restart();
        var raster = CushionRenderer.Render(layout, width, height, colors, true, CancellationToken.None);
        double rasterMs = watch.Elapsed.TotalMilliseconds;
        Check(raster.TileAtPixel.All(id => id >= 0 && id < layout.Tiles.Count), "every pixel has a file owner; no borders or gaps");
        bool pixelReference = true;
        for (int y = 1; y < height; y += 23)
            for (int x = 1; x < width; x += 29)
            {
                var tile = layout.Tiles[raster.Hit(x, y)];
                var n = tile.Surface.NormalAt(x + .5, y + .5);
                double cosine = (n.X - 2 * n.Y + 10) / (Math.Sqrt(105) * Math.Sqrt(n.X * n.X + n.Y * n.Y + 1));
                double light = (40 + 215 * Math.Max(0, cosine)) / 255;
                uint rgb = colors[0];
                int expected = unchecked((int)0xFF000000) | ((int)(((rgb >> 16) & 255) * light + .5) << 16) |
                    ((int)(((rgb >> 8) & 255) * light + .5) << 8) | (int)((rgb & 255) * light + .5);
                pixelReference &= raster.Pixels[y * width + x] == expected && tile.Bounds.Contains(x + .5, y + .5);
            }
        Check(pixelReference, "rendered pixels and hit ownership match the reference lighting model");
        var detailed = CushionRenderer.Render(layout, width, height, colors, true, CancellationToken.None, CushionRenderer.DefaultShadowDetail);
        Check(detailed.TileAtPixel.SequenceEqual(raster.TileAtPixel), "shadow adjustment preserves every file, position and pixel owner");
        Check(CushionSurface.Lighting(-12, 12) == CushionSurface.Lighting(-9, 9), "regression fixture reproduces classic clipped shadow plateau");
        Check(Math.Abs(CushionSurface.Lighting(-12, 12, .5) - CushionSurface.Lighting(-9, 9, .5)) > .005,
            "formerly identical shadow slopes regain a visible intensity difference");
        var shadowShades = new HashSet<int>();
        bool lightBounds = true;
        for (int y = 0; y <= 100; y++)
            for (int x = 0; x <= 100; x++)
            {
                double nx = -18 + x * .18, ny = 6 + y * .12;
                double oldLight = CushionSurface.Lighting(nx, ny), newLight = CushionSurface.Lighting(nx, ny, .5);
                if (oldLight != 40d / 255) throw new Exception("Shadow fixture escaped the clipped region.");
                shadowShades.Add((int)(178 * newLight + .5));
                lightBounds &= newLight > oldLight && newLight <= 1 && double.IsFinite(newLight);
            }
        Check(shadowShades.Count >= 8 && lightBounds, "dark-corner regression produces multiple shades without clipping or invalid brightness");
        Check(CushionSurface.Lighting(0, 0, .5) == CushionSurface.Lighting(0, 0) &&
            CushionSurface.Lighting(1, -1, .5) == CushionSurface.Lighting(1, -1), "shadow correction leaves bright slopes exactly unchanged");
        Check(CushionSurface.Lighting(-12, 12, 1) > CushionSurface.Lighting(-12, 12, .5), "shadow detail control can strengthen recovery");
        var detailedFlat = CushionRenderer.Render(layout, width, height, colors, false, CancellationToken.None, 1);
        Check(detailedFlat.Pixels.All(p => p == unchecked((int)0xFFB8BDC5)), "shadow detail does not alter flat color mode");
        var flat = CushionRenderer.Render(layout, width, height, colors, false, CancellationToken.None);
        Check(flat.Pixels.All(p => p == unchecked((int)0xFFB8BDC5)), "disabling shading fills all pixels without artificial separators");
        Check(raster.Hit(-1, 0) == -1 && raster.Hit(width, height - 1) == -1 && raster.Hit(0, height) == -1, "hit map rejects points outside the image");
        watch.Restart(); long hitSum = 0;
        for (int i = 0; i < 1_000_000; i++) hitSum += raster.Hit(i % width, (i * 7) % height);
        double hitMs = watch.Elapsed.TotalMilliseconds;
        Check(hitSum > 0, "one million direct pixel hit lookups complete");
        root.Children = [new DiskNode { Name = "huge", Parent = root, LogicalBytes = 1L << 50, FileCount = 1 }, deep];
        root.LogicalBytes = (1L << 50) + 60;
        var tiny = TreemapLayout.Build(root, index, width, height, SortMode.SizeDescending, CancellationToken.None);
        Check(tiny.Tiles.Count == 4 && tiny.Tiles.Count(t => t.Bounds.Area < 1) == 3, "subpixel descendants stay in layout rather than collapsing into a folder");
        var zoom = TreemapLayout.Build(end, index, width, height, SortMode.SizeDescending, CancellationToken.None);
        var zoomRaster = CushionRenderer.Render(zoom, width, height, [0xB8BDC5u, 0xB8BDC5u, 0xB8BDC5u], true, CancellationToken.None);
        Check(zoomRaster.VisibleFiles == 3, "entering a tiny folder reveals every file at the new scale");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { CushionRenderer.Render(layout, width, height, colors, true, cancelled.Token); throw new Exception("Render cancellation ignored"); }
        catch (OperationCanceledException) { Check(true, "background raster cancellation honored"); }
        UiText.SetLanguage("en");
        Check(UiText.T("Сканувати") == "Scan" && Display.Bytes(1024).EndsWith("KiB") && UiText.F("Файлів: {0}\nПапок: {1}\n", 3, 2) == "Files: 3\nFolders: 2\n", "English labels, number units and formatted messages");
        Check(FileKinds.Category(".mp4") == "Відео" && UiText.T(FileKinds.Category(".mp4")) == "Video", "language changes captions without changing filter identifiers");
        foreach (var pair in UiText.English)
        {
            var sourceFormat = System.Text.CompositeFormat.Parse(pair.Key);
            var targetFormat = System.Text.CompositeFormat.Parse(pair.Value);
            if (sourceFormat.MinimumArgumentCount != targetFormat.MinimumArgumentCount) throw new Exception("Translation arguments differ: " + pair.Key);
        }
        Check(true, "all English format strings preserve argument counts");
        UiText.SetLanguage("uk");
        Check(UiText.T("Сканувати") == "Сканувати" && Display.Bytes(1024).EndsWith("КіБ"), "Ukrainian labels and units restored");
        var report = new { Files = layout.Tiles.Count, Depth = layout.Tiles.Max(t => t.Depth), layoutMs, rasterMs, MillionHitQueriesMs = hitMs, VisibleAt1200x700 = raster.VisibleFiles, maxNormalError };
        File.WriteAllText(Path.Combine(workspace, "map-benchmark.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(report));
    }

}
