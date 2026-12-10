using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Canopy.Core;

namespace Canopy.App;

// Compare shadow softness on identical geometry; neither panel represents an old release.
internal static class ShadowRenderCheck
{
    public static async Task RunAsync(string path, string png)
    {
        const int width = 1390, height = 450;
        var scan = await Task.Run(() => path.EndsWith(".canopy", StringComparison.OrdinalIgnoreCase)
            ? Snapshot.Load(path) : new DiskScanner().ScanAsync(path, 0, CancellationToken.None).GetAwaiter().GetResult());
        if (!path.EndsWith(".canopy", StringComparison.OrdinalIgnoreCase)) Snapshot.Save(scan, png + ".canopy");
        var settings = AppSettings.Load();
        var index = ViewIndex.Build(scan.Root, SizeMetric.Logical, new(), CancellationToken.None);
        var layout = TreemapLayout.Build(scan.Root, index, width, height, settings.Sort, CancellationToken.None,
            settings.CushionHeight, settings.CushionScale);
        var colors = layout.Tiles.Select(t =>
        {
            var ext = t.Node.Extension; var category = FileKinds.Category(t.Node);
            var hex = settings.ColorByType ? (category == SystemFiles.Category ? null : settings.ExtensionColors.GetValueOrDefault(ext)) ?? settings.CategoryColors.GetValueOrDefault(category) ?? FileKinds.Color(category) : "#B8BDC5";
            return uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }).ToArray();
        var old = CushionRenderer.Render(layout, width, height, colors, true, CancellationToken.None, shadowDetail: .5);
        var timer = Stopwatch.StartNew();
        var improved = CushionRenderer.Render(layout, width, height, colors, true, CancellationToken.None, shadowDetail: CushionRenderer.FolderShadowDetail, localContrast: settings.LocalContrast);
        double newMs = timer.Elapsed.TotalMilliseconds;
        var bordered = CushionRenderer.Render(layout, width, height, colors, true, CancellationToken.None, shadowDetail: CushionRenderer.FolderShadowDetail, localContrast: settings.LocalContrast, tileBorders: true);
        if (!old.TileAtPixel.SequenceEqual(improved.TileAtPixel) || !old.TileAtPixel.SequenceEqual(bordered.TileAtPixel))
            throw new InvalidOperationException("Appearance changed pixel ownership.");
        BitmapSource Bitmap(int[] pixels) => BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var before = Bitmap(old.Pixels); var after = Bitmap(improved.Pixels);
        Save(before, png + ".before.png"); Save(after, png + ".after.png"); Save(Bitmap(bordered.Pixels), png + ".borders.png");
        var combined = new DrawingVisual();
        using (var dc = combined.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 21, 29)), null, new Rect(0, 0, width, height * 2 + 92));
            Label(dc, "Пом’якшення тіней 0,5", 12, 10); dc.DrawImage(before, new Rect(0, 40, width, height));
            Label(dc, "Спільний рельєф папок · тіні 0,25", 12, height + 56); dc.DrawImage(after, new Rect(0, height + 92, width, height));
        }
        MainWindow.SaveVisual(combined, png, width, height * 2 + 92);
        var corner = new DrawingVisual();
        using (var dc = corner.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 21, 29)), null, new Rect(0, 0, 920, 302));
            for (int i = 0; i < 2; i++)
            {
                Label(dc, i == 0 ? "Тіні 0,5" : "Спільний рельєф · тіні 0,25", 12 + i * 460, 12);
                dc.DrawImage(new CroppedBitmap(i == 0 ? before : after, new Int32Rect(16, 326, 220, 120)), new Rect(10 + i * 460, 52, 440, 240));
            }
        }
        MainWindow.SaveVisual(corner, png + ".corner.png", 920, 302);
        var positions = (from y in Enumerable.Range(326, 120) from x in Enumerable.Range(16, 220) select y * width + x).ToArray();
        static int Luma(int pixel) { uint p = (uint)pixel; return (int)((((p >> 16) & 255) * 54 + ((p >> 8) & 255) * 183 + (p & 255) * 19) >> 8); }
        var contrasts = positions.GroupBy(p => old.TileAtPixel[p]).Where(g => g.Key >= 0 && g.Count() >= 50).Select(g => new
        {
            Before = g.Max(p => Luma(old.Pixels[p])) - g.Min(p => Luma(old.Pixels[p])),
            After = g.Max(p => Luma(improved.Pixels[p])) - g.Min(p => Luma(improved.Pixels[p]))
        }).ToArray();
        var report = new
        {
            scan.Root.FileCount, scan.Root.DirectoryCount, scan.IssueCount, Tiles = layout.Tiles.Count,
            settings.CushionHeight, settings.CushionScale, settings.LocalContrast,
            RasterMilliseconds = newMs, CornerFilesMeasured = contrasts.Length,
            MedianWithinFileContrastBefore = contrasts.Select(c => c.Before).Order().ElementAt(contrasts.Length / 2),
            MedianWithinFileContrastAfter = contrasts.Select(c => c.After).Order().ElementAt(contrasts.Length / 2),
            RecoveredFiles = contrasts.Count(c => c.Before < 15 && c.After >= 15), PixelOwnershipUnchanged = true
        };
        File.WriteAllText(png + ".json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static void Label(DrawingContext dc, string text, double x, double y) => dc.DrawText(new FormattedText(text,
        CultureInfo.GetCultureInfo("uk-UA"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 18, Brushes.White, 1), new Point(x, y));
    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
