using Canopy.Core;

internal static partial class Program
{
    private static void CheckBrightness()
    {
        const int width = 96, height = 64;
        var node = new DiskNode { Name = "brightness.bin", LogicalBytes = 1, FileCount = 1 };
        var rect = new MapRect(0, 0, width, height);
        var layout = new MapLayout([new MapTile(node, rect, 1, false, 1, default(CushionSurface).AddRidge(rect, 1), 1)], []);
        foreach (bool light in new[] { false, true })
        {
            CushionRaster Draw(double brightness) => CushionRenderer.Render(layout, width, height, [0x8E9BB2], true, default,
                lightTheme: light, gamma: 2, whiteHighlights: true, brightness: brightness);
            var normal = Draw(1); var dim = Draw(.5); var bright = Draw(1.5);
            var previous = CushionRenderer.Render(layout, width, height, [0x8E9BB2], true, default,
                lightTheme: light, gamma: 2, whiteHighlights: true);
            Check(previous.Pixels.SequenceEqual(normal.Pixels), $"100% brightness preserves existing gradients, light={light}");
            foreach (int shift in new[] { 0, 8, 16 })
                Check(normal.Pixels.Zip(dim.Pixels).All(p => ((p.Second >> shift) & 255) <= ((p.First >> shift) & 255)) &&
                    normal.Pixels.Zip(bright.Pixels).All(p => ((p.Second >> shift) & 255) >= ((p.First >> shift) & 255)),
                    $"brightness scales channel {shift} monotonically without changing lighting direction, light={light}");
            Check(normal.TileAtPixel.SequenceEqual(dim.TileAtPixel) && normal.TileAtPixel.SequenceEqual(bright.TileAtPixel) &&
                normal.VisibleFiles == bright.VisibleFiles, $"brightness retains exact geometry and file ownership, light={light}");
            Check(normal.Pixels.SequenceEqual(Draw(double.NaN).Pixels) && Draw(-1).Pixels.SequenceEqual(Draw(.25).Pixels) &&
                Draw(10).Pixels.SequenceEqual(Draw(2).Pixels), $"brightness sanitizes invalid and out-of-range settings, light={light}");
        }
    }
}
