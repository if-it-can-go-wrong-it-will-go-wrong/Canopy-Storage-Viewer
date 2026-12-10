namespace Canopy.Core;

/// <summary>
/// Inherited parabolic surface z = A*x² + B*y² + C*x + D*y + constant.
/// van Wijk & van de Wetering, "Cushion Treemaps", equations (1)–(6).
/// Each descendant ADDS to its parent's surface. This is not a per-tile radial gradient.
/// </summary>
public readonly record struct CushionSurface(double A, double B, double C, double D)
{
    public CushionSurface AddRidge(MapRect r, double height)
    {
        if (r.Width <= 0 || r.Height <= 0 || height <= 0) return this;
        double ax = 4 * height / r.Width, by = 4 * height / r.Height;
        return new(A - ax, B - by, C + ax * (2 * r.X + r.Width), D + by * (2 * r.Y + r.Height));
    }
    public (double X, double Y) NormalAt(double x, double y) => (-(2 * A * x + C), -(2 * B * y + D));
    public double IntensityAt(double x, double y, double shadowDetail = 0)
    {
        var (nx, ny) = NormalAt(x, y);
        return Lighting(nx, ny, shadowDetail);
    }
    // Original frontal light [1,2,10], reflected vertically for top-down bitmap coordinates.
    // Ambient = 40/255; directional = 215/255, matching the authors' published model.
    public static double Lighting(double nx, double ny, double shadowDetail = 0)
    {
        const double invLightLength = .09759000729485332; // 1 / sqrt(105)
        double cosine = (nx - 2 * ny + 10) * invLightLength / Math.Sqrt(nx * nx + ny * ny + 1);
        // Smooth only the shadow cutoff; brighter slopes keep the original response.
        // This C1-continuous quadratic joins 0 at -softness to cosine at +softness.
        // This uses the same inherited surface everywhere, without local per-file lighting.
        // Zero gives the classic lighting exactly.
        double softness = Math.Clamp(shadowDetail, 0, 1);
        double diffuse = Math.Max(0, cosine);
        if (softness > 0 && cosine > -softness && cosine < softness)
        { double softened = cosine + softness; diffuse = softened * softened / (4 * softness); }
        return Math.Clamp((40 + 215 * diffuse) / 255, 0, 1);
    }
}

public sealed record CushionRaster(int Width, int Height, int[] Pixels, int[] TileAtPixel, int VisibleFiles)
{
    // Same pixel ownership is used for drawing and interaction: constant-time, no tree walk.
    public int Hit(double x, double y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return -1;
        return TileAtPixel[(int)y * Width + (int)x];
    }
}

public static class CushionRenderer
{
    public const double DefaultShadowDetail = .5;
    public const double DefaultLocalContrast = .5;
    public const double FolderShadowDetail = .25;
    public const double DefaultGamma = 2;
    public const double DefaultBrightness = 1;
    public static double NormalizeBrightness(double value) => double.IsFinite(value) ? Math.Clamp(value, .25, 2) : DefaultBrightness;
    public static CushionRaster Render(MapLayout layout, int width, int height, IReadOnlyList<uint> colors,
        bool cushions, CancellationToken token, double shadowDetail = 0, double localContrast = DefaultLocalContrast, bool tileBorders = false, bool lightTheme = false, int maxParallelism = 0,
        double gamma = 1, bool whiteHighlights = false, bool hatchRecycleBin = true, double brightness = DefaultBrightness)
    {
        if (width <= 0 || height <= 0 || colors.Count != layout.Tiles.Count) throw new ArgumentException("Invalid render dimensions or palette.");
        shadowDetail = double.IsFinite(shadowDetail) ? Math.Clamp(shadowDetail, 0, 1) : DefaultShadowDetail;
        localContrast = double.IsFinite(localContrast) ? Math.Clamp(localContrast, 0, 1) : DefaultLocalContrast;
        gamma = double.IsFinite(gamma) ? Math.Clamp(gamma, .5, 3) : DefaultGamma;
        brightness = NormalizeBrightness(brightness);
        // One small lookup table per material, not per tile. No pow() in the pixel loop.
        var tones = new Dictionary<uint, int[]>();
        if (cushions && (gamma != 1 || whiteHighlights || brightness != 1))
            foreach (uint color in colors)
            {
                token.ThrowIfCancellationRequested();
                if (!tones.ContainsKey(color)) tones.Add(color, BuildTones(color, lightTheme, gamma, whiteHighlights, brightness));
            }
        var pixels = new int[checked(width * height)];
        var hit = new int[pixels.Length];
        Array.Fill(hit, -1);
        int visible = 0;
        for (int id = 0; id < layout.Tiles.Count; id++)
        {
            if ((id & 511) == 0) token.ThrowIfCancellationRequested();
            var r = layout.Tiles[id].Bounds;
            var (x0, y0, x1, y1) = PixelBounds(r, width, height);
            if (x1 <= x0 || y1 <= y0) continue;
            visible++;
            for (int y = y0; y < y1; y++) Array.Fill(hit, id, y * width + x0, x1 - x0);
        }
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Min(maxParallelism > 0 ? maxParallelism : BackgroundWork.RenderWorkers, BackgroundWork.RenderWorkers) };
        Parallel.For(0, height, options, BackgroundWork.Enter, (y, _, background) =>
        {
            int offset = y * width, last = -2;
            double nx = 0, ny = 0, step = 0;
            uint color = 0;
            int[]? tone = null;
            bool recycled = false;
            for (int x = 0; x < width; x++)
            {
                int id = hit[offset + x];
                if (id < 0) { last = -2; pixels[offset + x] = lightTheme ? unchecked((int)0xFFEDF1F5) : unchecked((int)0xFF101822); continue; }
                if (id != last)
                {
                    var s = FileDetailSurface(layout.Tiles[id], localContrast);
                    (nx, ny) = s.NormalAt(x + .5, y + .5);
                    step = -2 * s.A; color = colors[id]; last = id;
                    tones.TryGetValue(color, out tone);
                    recycled = hatchRecycleBin && layout.Tiles[id].Node.IsRecycleBin;
                }
                double light = cushions ? CushionSurface.Lighting(nx, ny, shadowDetail) : 1;
                nx += step;
                bool hatch = recycled && (x + y) % 10 < 2;
                int red, green, blue;
                if (tone is not null)
                {
                    int rgb = tone[Math.Clamp((int)(light * 4095 + .5), 0, 4095)];
                    if (!hatch) { pixels[offset + x] = unchecked((int)0xFF000000) | rgb; continue; }
                    red = (rgb >> 16) & 255; green = (rgb >> 8) & 255; blue = rgb & 255;
                }
                else
                {
                    red = (int)(((color >> 16) & 255) * light + .5);
                    green = (int)(((color >> 8) & 255) * light + .5);
                    blue = (int)((color & 255) * light + .5);
                    if (lightTheme)
                    {
                        // A separate light material, preserving the inherited normal and local relief.
                        double t = Math.Clamp((light * 255 - 40) / 215, 0, 1);
                        static int Channel(double c, double shade, double highlight, double t)
                        { double lo = c * .25 + shade * .75, hi = c * .3 + highlight * .7; return (int)(lo + (hi - lo) * t + .5); }
                        red = Channel((color >> 16) & 255, 48, 252, t);
                        green = Channel((color >> 8) & 255, 62, 253, t);
                        blue = Channel(color & 255, 82, 255, t);
                    }
                    if (brightness != 1)
                    {
                        red = (int)Math.Clamp(red * brightness + .5, 0, 255);
                        green = (int)Math.Clamp(green * brightness + .5, 0, 255);
                        blue = (int)Math.Clamp(blue * brightness + .5, 0, 255);
                    }
                }
                if (hatch)
                {
                    // Overlay the recycle-bin hatch on the shaded material; retain both
                    // the inherited folder slope and each file's individual cushion.
                    red = (int)(red * .80);
                    green = (int)(green * .80);
                    blue = (int)(blue * .80);
                }
                pixels[offset + x] = unchecked((int)0xFF000000) | (red << 16) | (green << 8) | blue;
            }
            return background;
        }, background => background.Dispose());
        if (tileBorders) DrawBorders(layout, pixels, hit, width, height, token);
        return new CushionRaster(width, height, pixels, hit, visible);
    }

    // Sample pixel centers on shared boundaries without insets or separators.
    internal static (int Left, int Top, int Right, int Bottom) PixelBounds(MapRect r, int width, int height) =>
        (Math.Clamp((int)Math.Ceiling(r.X - .5), 0, width), Math.Clamp((int)Math.Ceiling(r.Y - .5), 0, height),
         Math.Clamp((int)Math.Ceiling(r.X + r.Width - .5), 0, width), Math.Clamp((int)Math.Ceiling(r.Y + r.Height - .5), 0, height));

    internal static int[] BuildTones(uint color, bool lightTheme, double gamma, bool whiteHighlights, double brightness = DefaultBrightness)
    {
        brightness = NormalizeBrightness(brightness);
        const double ambient = 40d / 255;
        var table = new int[4096];
        for (int i = 0; i < table.Length; i++)
        {
            double t = Math.Clamp((i / 4095d - ambient) / (1 - ambient), 0, 1);
            // Correct the diffuse range, preserving the ambient floor and its dark valleys.
            double corrected = Math.Pow(t, 1 / gamma);
            double reflection = 0;
            if (whiteHighlights)
            {
                // A broad reflection carries into the midtones. Ease it toward full
                // strength on brighter slopes while retaining the ambient floor.
                double shoulder = Math.Clamp((corrected - .46) / .29, 0, 1);
                double spread = .4 + .6 * shoulder * shoulder * (3 - 2 * shoulder);
                reflection = Math.Pow(corrected, 1.7) * spread;
            }
            int Channel(double c, double shade, double highlight)
            {
                double value = lightTheme
                    ? (c * .25 + shade * .75) * (1 - corrected) + (c * .3 + highlight * .7) * corrected
                    : c * (ambient + (1 - ambient) * corrected);
                return (int)Math.Clamp((value + (255 - value) * reflection) * brightness + .5, 0, 255);
            }
            table[i] = (Channel((color >> 16) & 255, 48, 252) << 16) |
                (Channel((color >> 8) & 255, 62, 253) << 8) | Channel(color & 255, 82, 255);
        }
        return table;
    }

    internal static CushionSurface FileDetailSurface(MapTile tile, double strength)
    {
        var s = tile.Surface;
        if (strength == .5 || tile.IsGroup || tile.RidgeHeight <= 0) return s;
        // Change only the file's existing, depth-decayed ridge (0.5–1.5x).
        // Never normalize the parent slope or inject a constant-height file cushion.
        var own = default(CushionSurface).AddRidge(tile.Bounds, tile.RidgeHeight);
        double amount = strength - .5;
        return new(s.A + own.A * amount, s.B + own.B * amount, s.C + own.C * amount, s.D + own.D * amount);
    }

    internal static void DrawBorders(MapLayout layout, int[] pixels, int[] owners, int width, int height, CancellationToken token)
    {
        var eligible = layout.Tiles.Select(t => t.Bounds.Width >= 4 && t.Bounds.Height >= 4).ToArray();
        for (int y = 0; y < height; y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, id = owners[p];
                if (id < 0 || !eligible[id]) continue;
                int right = x + 1 < width ? owners[p + 1] : id, below = y + 1 < height ? owners[p + width] : id;
                if ((right < 0 || right == id || !eligible[right]) && (below < 0 || below == id || !eligible[below])) continue;
                // One physical pixel, on only one side of a shared edge; no gaps or hit-map changes.
                uint rgb = (uint)pixels[p];
                pixels[p] = unchecked((int)0xFF000000) | ((int)(((rgb >> 16) & 255) * .5) << 16) |
                    ((int)(((rgb >> 8) & 255) * .5) << 8) | (int)((rgb & 255) * .5);
            }
        }
    }
}
