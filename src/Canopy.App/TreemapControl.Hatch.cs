using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Canopy.Core;

namespace Canopy.App;

public sealed partial class TreemapControl
{
    private static readonly Color DeletedLightInk = Color.FromRgb(124, 136, 151);
    private static readonly Color DeletedDarkInk = Color.FromRgb(98, 111, 128);
    private static readonly Brush RecycleHatch = CreateHatch(Color.FromArgb(60, 0, 0, 0));
    private static readonly Brush DeletedLightHatch = CreateHatch(DeletedLightInk);
    private static readonly Brush DeletedDarkHatch = CreateHatch(DeletedDarkInk);

    private static Brush CreateHatch(Color ink)
    {
        // Repeat a soft diagonal band in screen coordinates, with matching endpoints
        // so it stays continuous through a period boundary and at fractional DPI.
        var clear = Color.FromArgb(0, ink.R, ink.G, ink.B);
        var hatch = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0), EndPoint = new Point(5, 5),
            SpreadMethod = GradientSpreadMethod.Repeat,
            GradientStops = [new(ink, 0), new(ink, .04), new(clear, .16), new(clear, .84), new(ink, .96), new(ink, 1)]
        };
        hatch.Freeze();
        return hatch;
    }

    private static MapRect[] RecycleAreas(MapLayout map, DiskNode root)
    {
        if (map.Tiles.Count == 0) return [];
        // The folder fills its rectangle, and its descendants inherit recycle status.
        return map.Frames.Where(frame => frame.Node.IsRecycleBin &&
            (ReferenceEquals(frame.Node, root) || frame.Node.Parent?.IsRecycleBin != true)).Select(frame => frame.Bounds).ToArray();
    }

    private void DrawMap(DrawingContext dc, BitmapSource image, MapRect[] areas)
    {
        dc.DrawImage(image, new Rect(RenderSize));
        foreach (var area in areas) DrawHatch(dc, RecycleHatch, ScreenRect(area));
    }

    private void DrawHatch(DrawingContext dc, Brush hatch, Rect area)
    {
        dc.PushClip(new RectangleGeometry(area));
        // Only the clip follows the resized map. The pattern keeps its angle and spacing.
        dc.DrawRectangle(hatch, null, new Rect(RenderSize));
        dc.Pop();
    }
}
