using Canopy.Core;

internal static partial class Program
{
    private static void CheckGamma()
    {
        const int width = 240, height = 160;
        var node = new DiskNode { Name = "gray.bin", LogicalBytes = 1, FileCount = 1 };
        var rect = new MapRect(0, 0, width, height);
        var tile = new MapTile(node, rect, 1, false, 1, default(CushionSurface).AddRidge(rect, 1), 1);
        var layout = new MapLayout([tile], []);
        uint[] palette = [0x8E9BB2];
        static int MinChannel(int pixel) => Math.Min((pixel >> 16) & 255, Math.Min((pixel >> 8) & 255, pixel & 255));
        foreach (bool light in new[] { false, true })
        {
            var old = CushionRenderer.Render(layout, width, height, palette, true, default, lightTheme: light);
            var linear = CushionRenderer.Render(layout, width, height, palette, true, default, lightTheme: light, whiteHighlights: true);
            var corrected = CushionRenderer.Render(layout, width, height, palette, true, default, lightTheme: light, gamma: 2, whiteHighlights: true);
            Check(corrected.Pixels.Max(MinChannel) >= 250, "gray gradient reaches near-white in " + (light ? "light" : "dark") + " theme");
            Check(corrected.TileAtPixel.SequenceEqual(old.TileAtPixel) && corrected.VisibleFiles == old.VisibleFiles,
                "gamma preserves all file areas and hit positions in " + (light ? "light" : "dark") + " theme");
            Check(corrected.Pixels.Zip(linear.Pixels).All(p => MinChannel(p.First) >= MinChannel(p.Second)) &&
                corrected.Pixels.Average(MinChannel) > linear.Pixels.Average(MinChannel) + 10,
                "gamma 2 visibly raises midtones without reversing light order");
            // The old fixed reflection changed this near-white footprint by only a few pixels.
            var broad = CushionRenderer.Render(layout, width, height, palette, true, default, lightTheme: light, gamma: 3, whiteHighlights: true);
            int NearWhite(CushionRaster image) => image.Pixels.Count(pixel => MinChannel(pixel) >= 245);
            int narrowArea = NearWhite(linear), defaultArea = NearWhite(corrected);
            Check(narrowArea > 0 && defaultArea >= 2 * narrowArea && NearWhite(broad) >= 1.4 * defaultArea,
                "gamma broadens the near-white footprint at fixed tile geometry in " + (light ? "light" : "dark") + " theme");
            var shadowLayout = new MapLayout([tile with { Surface = new CushionSurface(0, 0, 20, -20) }], []);
            var oldShadow = CushionRenderer.Render(shadowLayout, width, height, palette, true, default, lightTheme: light);
            var newShadow = CushionRenderer.Render(shadowLayout, width, height, palette, true, default, lightTheme: light, gamma: 2, whiteHighlights: true);
            Check(oldShadow.Pixels.SequenceEqual(newShadow.Pixels), "gamma keeps the ambient shadow floor in " + (light ? "light" : "dark") + " theme");
        }
        var colorMap = CushionRenderer.Render(layout, width, height, [0xFF8B62], true, default, gamma: 2, whiteHighlights: true);
        Check(colorMap.Pixels.Any(p => ((p >> 16) & 255) - (p & 255) > 60), "category colors survive outside the white highlight");
        // A steep inherited slope reproduces the former white spot on a gray field.
        var steep = new MapLayout([tile with { Surface = default(CushionSurface).AddRidge(rect, 2), RidgeHeight = 2 }], []);
        var bubble = CushionRenderer.Render(steep, width, height, palette, true, default,
            shadowDetail: CushionRenderer.FolderShadowDetail, gamma: CushionRenderer.DefaultGamma, whiteHighlights: true);
        double ShareAt(int level) => bubble.Pixels.Count(pixel => MinChannel(pixel) >= level) / (double)bubble.Pixels.Length;
        Check(ShareAt(128) >= .20 && ShareAt(160) >= .07 && ShareAt(240) < .02 && bubble.Pixels.Min(MinChannel) < 55,
            "steep gradients retain dark edges and a small white center surrounded by broad midtones at default gamma");
        var flat = CushionRenderer.Render(layout, width, height, palette, false, default, gamma: 2, whiteHighlights: true);
        Check(flat.Pixels.All(p => p == unchecked((int)0xFF8E9BB2)), "gamma does not modify flat color mode");
        var valid = CushionRenderer.Render(layout, width, height, palette, true, default, maxParallelism: 1, gamma: 2, whiteHighlights: true);
        foreach (int workers in new[] { 2, 4 })
        {
            var parallel = CushionRenderer.Render(layout, width, height, palette, true, default, maxParallelism: workers, gamma: 2, whiteHighlights: true);
            Check(valid.Pixels.SequenceEqual(parallel.Pixels) && valid.TileAtPixel.SequenceEqual(parallel.TileAtPixel),
                $"up to {workers} raster workers produce the same gradients and file hit targets as one worker");
        }
        var invalid = CushionRenderer.Render(layout, width, height, palette, true, default, gamma: double.NaN, whiteHighlights: true);
        Check(valid.Pixels.SequenceEqual(invalid.Pixels), "invalid gamma safely uses the default");
        CheckBrightness();
    }
}
