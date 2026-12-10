using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private static async Task CheckRecycleAppearanceAsync(string png)
    {
        var root = new DiskNode { Name = @"C:\", IsDirectory = true, EnumerationFinished = true };
        var bin = new DiskNode { Name = "$Recycle.Bin", Parent = root, IsDirectory = true, EnumerationFinished = true };
        var ordinary = new DiskNode { Name = "Ordinary", Parent = root, IsDirectory = true, EnumerationFinished = true };
        foreach (var folder in new[] { bin, ordinary })
        {
            folder.Children = new long[] { 90, 64, 48, 32, 24, 16, 8 }.Select((size, i) => new DiskNode
            { Name = $"file-{i}.dat", Parent = folder, LogicalBytes = size, FileCount = 1, EnumerationFinished = true }).ToArray();
            folder.LogicalBytes = folder.Children.Sum(n => n.LogicalBytes); folder.FileCount = folder.Children.Length;
        }
        root.Children = [bin, ordinary]; root.LogicalBytes = bin.LogicalBytes + ordinary.LogicalBytes;
        var index = ViewIndex.Build(root, SizeMetric.Logical, new(), default);
        foreach (bool light in new[] { false, true })
        {
            var settings = new AppSettings { LightTheme = light, CategoryColors = new() { [RecycleBinFiles.Category] = "#77808B", ["Інше"] = "#77808B" } };
            var plain = new TreemapControl(); var hatched = new TreemapControl();
            Arrange(plain, 800, 320); Arrange(hatched, 800, 320);
            foreach (var node in bin.Walk()) node.IsRecycleBin = false;
            await plain.SetAsync(root, index, settings, default);
            SystemFiles.Reclassify(root);
            await hatched.SetAsync(root, index, settings, default);
            var area = hatched.CurrentLayout.Frames.Single(f => f.Node == bin).Bounds;
            int revision = hatched.RasterRevision;
            foreach (var (width, height, scale) in new[] { (800, 320, 1d), (973, 347, 1d), (619, 387, 1.25) })
            {
                Arrange(plain, width, height); Arrange(hatched, width, height);
                int pixelWidth = (int)Math.Ceiling(width * scale), pixelHeight = (int)Math.Ceiling(height * scale);
                var basePixels = Capture(plain, pixelWidth, pixelHeight, scale);
                var hatchPixels = Capture(hatched, pixelWidth, pixelHeight, scale);
                for (int y = 4; y < pixelHeight - 4; y += 7)
                    for (int x = 4; x < pixelWidth - 4; x++)
                    {
                        double mapX = (x + .5) * 800 / (scale * width), mapY = (y + .5) * 320 / (scale * height);
                        if (Math.Abs(mapX - area.X) < 2 || Math.Abs(mapX - area.X - area.Width) < 2 ||
                            Math.Abs(mapY - area.Y) < 2 || Math.Abs(mapY - area.Y - area.Height) < 2) continue;
                        double phase = ((x + y + 1) / scale) % 10;
                        int pos = y * pixelWidth + x;
                        int delta = (basePixels[pos] & 255) - (hatchPixels[pos] & 255);
                        if (!area.Contains(mapX, mapY) || phase is > 2 and < 8)
                        {
                            if (Math.Abs(delta) > 1) throw new InvalidOperationException($"Recycle hatch spilled outside its stripe or folder at {width}x{height} ({scale:P0}), pixel {x},{y}.");
                        }
                        else if ((phase < .35 || phase > 9.65) && delta < 4)
                            throw new InvalidOperationException($"A recycle stripe broke or moved at {width}x{height} ({scale:P0}), pixel {x},{y}.");
                    }
                var center = new Point((area.X + area.Width / 2) * width / 800, (area.Y + area.Height / 2) * height / 320);
                Expect(hatched.HitNode(center)?.IsRecycleBin == true && hatched.RasterRevision == revision,
                    "Resizing the hatch changed the hit target or rebuilt the bitmap.");
            }
            SaveVisual(hatched, png + (light ? ".recycle-light.png" : ".recycle-dark.png"), 619, 387);
        }

        static void Arrange(TreemapControl map, int width, int height)
        {
            var size = new Size(width, height);
            map.Measure(size); map.Arrange(new Rect(size)); map.UpdateLayout();
        }
        static int[] Capture(TreemapControl map, int width, int height, double scale)
        {
            var raster = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            raster.Render(map);
            var pixels = new int[width * height];
            raster.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }
    }
}
