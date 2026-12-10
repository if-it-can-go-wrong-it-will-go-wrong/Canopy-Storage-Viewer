using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Canopy.Core;

namespace Canopy.App;

internal static class GammaRenderCheck
{
    public static async Task RunAsync(string path, string png)
    {
        const int width = 1390, height = 580;
        var scan = await new DiskScanner().ScanAsync(path, 0, default);
        var settings = AppSettings.Load();
        var index = ViewIndex.Build(scan.Root, SizeMetric.Logical, new(), default);
        var layout = TreemapLayout.Build(scan.Root, index, width, height, settings.Sort, default,
            settings.CushionHeight, settings.CushionScale, pixelVisibleOnly: true);
        var colors = layout.Tiles.Select(t =>
        {
            var category = FileKinds.Category(t.Node);
            var hex = settings.ColorByType ? settings.CategoryColors.GetValueOrDefault(category) ?? FileKinds.Color(category) : "#B8BDC5";
            return uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }).ToArray();
        var metrics = new List<object>();
        foreach (bool light in new[] { false, true })
        {
            var before = CushionRenderer.Render(layout, width, height, colors, true, default,
                shadowDetail: CushionRenderer.FolderShadowDetail, localContrast: settings.LocalContrast, lightTheme: light, gamma: 1, whiteHighlights: true);
            var timer = Stopwatch.StartNew();
            var after = CushionRenderer.Render(layout, width, height, colors, true, default,
                shadowDetail: CushionRenderer.FolderShadowDetail, localContrast: settings.LocalContrast, lightTheme: light, gamma: 2, whiteHighlights: true);
            double ms = timer.Elapsed.TotalMilliseconds;
            if (!before.TileAtPixel.SequenceEqual(after.TileAtPixel)) throw new InvalidOperationException("Gamma changed file ownership.");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(light ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(16, 21, 29)), null, new Rect(0, 0, width, height * 2 + 80));
                for (int i = 0; i < 2; i++)
                {
                    int top = i * (height + 40);
                    dc.DrawText(new FormattedText(i == 0 ? "Гама 1,0" : "Гама 2,0",
                        CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 19, light ? Brushes.Black : Brushes.White, 1), new Point(12, top + 8));
                    dc.DrawImage(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
                        i == 0 ? before.Pixels : after.Pixels, width * 4), new Rect(0, top + 40, width, height));
                }
            }
            MainWindow.SaveVisual(visual, png + (light ? ".light.png" : ".dark.png"), width, height * 2 + 80);
            metrics.Add(new { LightTheme = light, RasterMs = ms, after.VisibleFiles, MaxBefore = before.Pixels.Max(p => p & 255), MaxAfter = after.Pixels.Max(p => p & 255) });
        }
        File.WriteAllText(png + ".json", JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
    }
}
