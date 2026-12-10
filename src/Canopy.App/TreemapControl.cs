using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Canopy.Core;

namespace Canopy.App;

public sealed partial class TreemapControl : FrameworkElement
{
    private readonly VisualCollection visuals;
    private readonly DrawingVisual surface = new(), deletedSurface = new(), overlay = new();
    private Dictionary<DiskNode, MapRect> bounds = [];
    private MapLayout layout = new([], []);
    private CushionRaster? raster;
    private BitmapSource? bitmap;
    private MapRect[] recycleAreas = [];
    private readonly DrawingGroup fadeLayer = new();
    private DiskNode? selected, hovered;
    internal MapTile? HoveredGroup { get; private set; }
    private Point pendingHoverPoint;
    private readonly DispatcherTimer hoverTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
    private CancellationTokenSource? renderCts;
    private long requestVersion;
    private RenderKey? renderedKey;
    public event Action<DiskNode?>? Selected;
    public event Action<DiskNode?>? Clicked;
    public event Action<DiskNode?>? Hovered;
    public event Func<DiskNode, Task>? EnterNode;
    public event Action<DiskNode, Point>? ContextRequested;
    public event Action? LayoutSizeChanged;
    public MapLayout CurrentLayout => layout;
    public DiskNode? Root { get; private set; }
    public int RasterRevision { get; private set; }
    internal int CompletedPreviewReuses { get; private set; }
    internal string RenderBackend { get; private set; } = "";
    internal event Action<string>? RenderBackendChanged;
    public double LastLayoutMilliseconds { get; private set; }
    public double LastRasterMilliseconds { get; private set; }
    public int PixelVisibleFiles => raster?.VisibleFiles ?? 0;
    internal bool HasHoveredNode => hovered is not null;
    internal DiskNode? SelectedNode => selected;
    internal bool IsPreviewAnimating => fadeLayer.HasAnimatedProperties;
    private sealed record RenderKey(DiskNode Root, ViewIndex Index, int Width, int Height,
        double HeightFactor, double Scale, double LocalContrast, double Gamma, double Brightness, bool Colors, int Palette, SortMode Sort, bool LightTheme, bool UseGpu);

    public TreemapControl()
    {
        visuals = new VisualCollection(this) { surface, deletedSurface, overlay };
        ClipToBounds = true; Cursor = Cursors.Hand;
        SizeChanged += (_, _) => { DrawBase(); RefreshDeleted(); DrawOverlay(); LayoutSizeChanged?.Invoke(); };
        MouseLeave += (_, _) => ClearHover();
        Unloaded += (_, _) => hoverTimer.Stop();
        hoverTimer.Tick += (_, _) =>
        {
            hoverTimer.Stop();
            HoverAt(pendingHoverPoint);
        };
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }
    protected override int VisualChildrenCount => visuals.Count;
    protected override Visual GetVisualChild(int index) => visuals[index];
    protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    { base.OnDpiChanged(oldDpi, newDpi); LayoutSizeChanged?.Invoke(); }

    public void Clear()
    {
        hoverTimer.Stop();
        ClearNavigationCache();
        requestVersion++; renderCts?.Cancel(); renderedKey = null;
        fadeLayer.BeginAnimation(DrawingGroup.OpacityProperty, null); fadeLayer.Opacity = 1;
        using (fadeLayer.Open()) { }
        Root = null; layout = new([], []); raster = null; bitmap = null; recycleAreas = []; bounds.Clear(); selected = hovered = null; HoveredGroup = null;
        SetRenderBackend("");
        using (surface.RenderOpen()) { }
        using (deletedSurface.RenderOpen()) { }
        using (overlay.RenderOpen()) { }
    }
    private void SetRenderBackend(string backend)
    {
        if (RenderBackend == backend) return;
        RenderBackend = backend;
        RenderBackendChanged?.Invoke(backend);
    }
    public void CancelPendingRender()
    {
        requestVersion++; renderCts?.Cancel();
        fadeLayer.BeginAnimation(DrawingGroup.OpacityProperty, null); fadeLayer.Opacity = 1;
        DrawBase();
    }
    internal Task RedrawAsync(AppSettings options, CancellationToken token = default) =>
        Root is { } root && renderedKey is { } key ? SetAsync(root, key.Index, options, token) : Task.CompletedTask;
    internal bool FinishPreview(DiskNode source, ViewIndex index)
    {
        if (bitmap is null || renderedKey is null || Root is null || Root.Identity != source ||
            index.Filtered || index.Metric != SizeMetric.Logical || Root.LogicalBytes != source.LogicalBytes ||
            Root.FileCount != source.FileCount || layout.Tiles.Any(t => t.IsGroup && t.GroupedFiles == 0 && !t.IsCollapsedFolder)) return false;
        // Preview files already reference the source nodes. Rebind only the folder
        // frames so preview folder copies can be released, keeping tiles and pixels.
        ClearNavigationCache();
        layout = new MapLayout(layout.Tiles,
            layout.Frames.Select(f => f with { Node = f.Node.Identity }).ToArray());
        Root = source; selected = selected?.Identity; hovered = hovered?.Identity;
        renderedKey = renderedKey with { Root = source, Index = index };
        CompletedPreviewReuses++;
        return true;
    }
    public async Task SetAsync(DiskNode root, ViewIndex index, AppSettings options, CancellationToken token, bool animate = false, bool lowImpactPreview = false)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        int height = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        if ((long)width * height > 4_000_000)
        {
            double scale = Math.Sqrt(4_000_000d / ((long)width * height));
            width = Math.Max(1, (int)(width * scale)); height = Math.Max(1, (int)(height * scale));
        }
        var ext = new Dictionary<string, string>(options.ExtensionColors, StringComparer.OrdinalIgnoreCase);
        var categories = new Dictionary<string, string>(options.CategoryColors);
        var hash = new HashCode();
        foreach (var pair in ext.OrderBy(p => p.Key)) { hash.Add(pair.Key); hash.Add(pair.Value); }
        foreach (var pair in categories.OrderBy(p => p.Key)) { hash.Add(pair.Key); hash.Add(pair.Value); }
        var key = new RenderKey(root, index, width, height,
            options.CushionHeight, options.CushionScale, options.LocalContrast, options.Gamma, options.Brightness, options.ColorByType, hash.ToHashCode(), options.Sort, options.LightTheme, options.UseGpu);
        token.ThrowIfCancellationRequested();
        // Returning to the displayed folder must also invalidate a pending different-folder render.
        renderCts?.Cancel(); var version = ++requestVersion;
        if (renderedKey is { } previousKey && key with { Root = previousKey.Root } != previousKey) ClearNavigationCache();
        else if (!animate && renderedKey is not null) CacheCurrentMap(renderedKey);
        if (key == renderedKey) return;
        if (!animate && navigationCache.TryGet(key, out var cached))
        {
            Root = root; layout = cached.Layout; raster = cached.Raster; bitmap = cached.Bitmap; bounds = cached.Bounds;
            recycleAreas = cached.RecycleAreas;
            SetRenderBackend(cached.Backend);
            renderedKey = key; RasterRevision++; CacheHits++;
            LastLayoutMilliseconds = LastRasterMilliseconds = 0;
            if (hovered is not null && !bounds.ContainsKey(hovered)) { hovered = null; Hovered?.Invoke(null); }
            fadeLayer.BeginAnimation(DrawingGroup.OpacityProperty, null); fadeLayer.Opacity = 1;
            using (fadeLayer.Open()) { }
            DrawBase(); RefreshDeleted(); DrawOverlay(); return;
        }
        renderCts?.Dispose(); renderCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renderToken = renderCts.Token;
        var sort = options.Sort;
        var priorKey = renderedKey;
        bool reuseGeometry = priorKey is not null && key with { LocalContrast = priorKey.LocalContrast, Gamma = priorKey.Gamma,
            Brightness = priorKey.Brightness, Colors = priorKey.Colors, Palette = priorKey.Palette, LightTheme = priorKey.LightTheme, UseGpu = priorKey.UseGpu } == priorKey;
        var cachedLayout = layout; var cachedBounds = bounds; var cachedRecycleAreas = recycleAreas;
        var prepared = await Task.Run(() =>
        {
            using var background = BackgroundWork.Enter();
            var timer = Stopwatch.StartNew();
            var next = reuseGeometry ? cachedLayout : TreemapLayout.Build(root, index, width, height, sort, renderToken,
                key.HeightFactor, key.Scale, pixelVisibleOnly: true, groupTinyFiles: true, collapseFolders: true);
            double layoutMs = timer.Elapsed.TotalMilliseconds; timer.Restart();
            var palette = new uint[next.Tiles.Count];
            var colorCache = new Dictionary<(string Extension, string Category), uint>();
            for (int i = 0; i < palette.Length; i++)
            {
                var tile = next.Tiles[i]; var node = tile.Node; var extension = ext.Count > 0 ? node.Extension : "";
                var category = tile.GroupCategory ?? FileKinds.Category(node);
                var colorKey = (ext.ContainsKey(extension) && category is not (SystemFiles.Category or RecycleBinFiles.Category) ? extension : "", category);
                if (!colorCache.TryGetValue(colorKey, out uint color))
                {
                    var hex = key.Colors || node.IsRecycleBin ? (category is SystemFiles.Category or RecycleBinFiles.Category ? null : ext.GetValueOrDefault(extension)) ?? categories.GetValueOrDefault(category) ?? FileKinds.Color(category) : "#B8BDC5";
                    color = uint.TryParse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed) ? parsed & 0xFFFFFF : 0x8E9BB2;
                    colorCache[colorKey] = color;
                }
                palette[i] = color;
            }
            string backend = "CPU";
            var accelerated = key.UseGpu ? GpuCushionRenderer.TryRender(next, width, height, palette, false, key.LightTheme,
                CushionRenderer.FolderShadowDetail, key.LocalContrast, key.Gamma, renderToken, out backend, key.Brightness) : null;
            var pixels = accelerated ??
                CushionRenderer.Render(next, width, height, palette, true, renderToken, shadowDetail: CushionRenderer.FolderShadowDetail,
                    localContrast: key.LocalContrast, lightTheme: key.LightTheme,
                    gamma: key.Gamma, whiteHighlights: true, hatchRecycleBin: false, brightness: key.Brightness);
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, width * 4);
            image.Freeze();
            var lookup = reuseGeometry ? cachedBounds : new Dictionary<DiskNode, MapRect>(next.Tiles.Count + next.Frames.Count);
            if (!reuseGeometry)
            {
                foreach (var frame in next.Frames) lookup[frame.Node.Identity] = frame.Bounds;
                foreach (var tile in next.Tiles)
                    if (!tile.IsGroup) lookup[tile.Node.Identity] = tile.Bounds;
            }
            var recycle = reuseGeometry ? cachedRecycleAreas : RecycleAreas(next, root);
            return (next, pixels, image, lookup, recycle, backend, layoutMs, rasterMs: timer.Elapsed.TotalMilliseconds);
        }, renderToken);
        if (animate) await Dispatcher.InvokeAsync(PresentFrame, DispatcherPriority.Background, renderToken);
        else PresentFrame();

        void PresentFrame()
        {
            renderToken.ThrowIfCancellationRequested();
            if (version != requestVersion) return;
            var previous = bitmap; var previousRecycleAreas = recycleAreas;
            Root = root; layout = prepared.next; raster = prepared.pixels; bitmap = prepared.image;
            bounds = prepared.lookup; recycleAreas = prepared.recycle;
            SetRenderBackend(prepared.backend);
            if (hovered is not null && !bounds.ContainsKey(hovered)) { hovered = null; Hovered?.Invoke(null); }
            renderedKey = key; RasterRevision++; RasterBuilds++;
            LastLayoutMilliseconds = prepared.layoutMs; LastRasterMilliseconds = prepared.rasterMs;
            if (!animate || lowImpactPreview)
            {
                fadeLayer.BeginAnimation(DrawingGroup.OpacityProperty, null); fadeLayer.Opacity = 1;
                using (fadeLayer.Open()) { }
                if (!animate) CacheCurrentMap(key);
            }
            if (animate && !lowImpactPreview && previous is not null && previous.PixelWidth == bitmap.PixelWidth && previous.PixelHeight == bitmap.PixelHeight)
            {
                using (var layer = fadeLayer.Open()) DrawMap(layer, bitmap, recycleAreas);
                using (var dc = surface.RenderOpen()) { DrawMap(dc, previous, previousRecycleAreas); dc.DrawDrawing(fadeLayer); }
                fadeLayer.BeginAnimation(DrawingGroup.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(100)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else DrawBase();
            RefreshDeleted(); DrawOverlay();
        }
    }
    public void RefreshDeleted()
    {
        using var dc = deletedSurface.RenderOpen();
        if (raster is null || Root is null || (!Root.IsDeleted && !Root.HasDeletedDescendants)) return;
        bool light = renderedKey?.LightTheme == true;
        var background = new SolidColorBrush(light ? Color.FromRgb(207, 212, 219) : Color.FromRgb(42, 49, 59));
        var ink = new SolidColorBrush(light ? DeletedLightInk : DeletedDarkInk);
        var hatch = light ? DeletedLightHatch : DeletedDarkHatch;
        void Mark(MapRect box)
        {
            var rect = ScreenRect(box);
            dc.DrawRectangle(background, null, rect);
            DrawHatch(dc, hatch, rect);
            if (rect.Width < 22 || rect.Height < 22) return;
            double half = Math.Min(9, Math.Min(rect.Width, rect.Height) * .25);
            var center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            var cross = new Pen(ink, 2.5);
            dc.DrawLine(cross, new Point(center.X - half, center.Y - half), new Point(center.X + half, center.Y + half));
            dc.DrawLine(cross, new Point(center.X - half, center.Y + half), new Point(center.X + half, center.Y - half));
        }
        // Paint a deleted folder once, covering all its descendants without thousands of visuals.
        foreach (var frame in layout.Frames)
            if (frame.Node.IsDeleted && (frame.Node.Parent?.IsDeleted != true || ReferenceEquals(frame.Node, Root))) Mark(frame.Bounds);
        foreach (var tile in layout.Tiles)
        {
            if (tile.Node.IsDeleted && tile.Node.Parent?.IsDeleted != true && !tile.Node.IsDirectory) Mark(tile.Bounds);
            else if (tile.IsCollapsedFolder && tile.Node.HasDeletedDescendants && !tile.Node.IsDeleted)
            {
                // A deleted file inside an aggregate marks its folder until the next scan.
                var rect = ScreenRect(tile.Bounds);
                double halfX = Math.Min(5, rect.Width * .25), halfY = Math.Min(5, rect.Height * .25);
                var center = new Point(rect.Right - halfX, rect.Top + halfY);
                var pen = new Pen(ink, 1.5);
                dc.PushClip(new RectangleGeometry(rect));
                dc.DrawLine(pen, new Point(center.X - halfX, center.Y - halfY), new Point(center.X + halfX, center.Y + halfY));
                dc.DrawLine(pen, new Point(center.X - halfX, center.Y + halfY), new Point(center.X + halfX, center.Y - halfY));
                dc.Pop();
            }
        }
    }
    private void DrawBase()
    {
        using var dc = surface.RenderOpen();
        if (bitmap is not null) DrawMap(dc, bitmap, recycleAreas);
    }
    public void Select(DiskNode? node)
    { if (ReferenceEquals(node, selected)) return; selected = node; DrawOverlay(); }
    public void RefreshOverlay() => DrawOverlay();
    private Rect ScreenRect(MapRect r)
    {
        if (raster is null) return Rect.Empty;
        double sx = ActualWidth / raster.Width, sy = ActualHeight / raster.Height;
        return new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy);
    }
    private void DrawOverlay()
    {
        using var dc = overlay.RenderOpen();
        if (raster is null) return;
        bool light = renderedKey?.LightTheme == true;
        void Outline(DiskNode node, Color color, double thickness)
        {
            if (node.Identity == Root?.Identity || !bounds.TryGetValue(node.Identity, out var box)) return;
            var rect = ScreenRect(box);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            // A one-DIP dark keyline keeps bright selection colors visible on white crests.
            if (light) dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(220, 14, 24, 38)), thickness + 2), rect);
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(color), thickness), rect);
        }
        if (FolderInView(hovered) is { } parent) Outline(parent, light ? Color.FromRgb(255, 228, 92) : Color.FromRgb(255, 224, 144), light ? 2 : 1.5);
        if (hovered is not null) Outline(hovered, light ? Colors.White : Color.FromRgb(245, 255, 250), light ? 1.5 : 1);
        if (selected is not null) Outline(selected, light ? Color.FromRgb(56, 239, 255) : Color.FromRgb(139, 255, 204), light ? 2.5 : 2);
        // Hover details use the window status line, never a popup covering the map.
    }
    private MapTile? HitTile(Point p)
    {
        if (raster is null || ActualWidth <= 0 || ActualHeight <= 0) return null;
        int id = raster.Hit(p.X * raster.Width / ActualWidth, p.Y * raster.Height / ActualHeight);
        return id < 0 ? null : layout.Tiles[id];
    }
    public DiskNode? HitNode(Point p) => HitTile(p)?.Node;
    // Also used by the UI performance regression check. No mouse injection is required.
    public void HoverAt(Point p)
    {
        var tile = HitTile(p);
        var node = tile?.Node;
        var group = tile is { GroupedFiles: > 0 } or { IsCollapsedFolder: true } ? tile : null;
        if (ReferenceEquals(node, hovered) && ReferenceEquals(group, HoveredGroup)) return;
        HoveredGroup = group;
        hovered = node; DrawOverlay(); Hovered?.Invoke(node);
    }
    internal void QueueHover(Point point)
    {
        pendingHoverPoint = point;
        // Coalesce mouse events into one overlay and status update per interval.
        if (!hoverTimer.IsEnabled) hoverTimer.Start();
    }
    internal void ClearHover()
    {
        hoverTimer.Stop();
        HoverAt(new Point(-1, -1));
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        QueueHover(e.GetPosition(this));
    }
    protected override async void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e); Focus();
        e.Handled = true;
        await ClickAtAsync(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }
    public Task ClickAtAsync(Point point, int clickCount = 1, bool control = false)
    {
        var tile = HitTile(point);
        var node = tile?.Node;
        if (clickCount == 2 && node is { IsDeleted: false })
        {
            var folder = tile?.IsCollapsedFolder == true ? node : control && !node.IsDirectory ? node.Parent : FolderInView(node);
            if (folder is { IsDeleted: false } && folder.Identity != Root?.Identity) return EnterNode?.Invoke(folder) ?? Task.CompletedTask;
        }
        if (tile?.IsCollapsedFolder == true) Selected?.Invoke(node);
        else Clicked?.Invoke(node);
        return Task.CompletedTask;
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var p = e.GetPosition(this); var node = HitNode(p);
        if (node is not null) { Select(node); Selected?.Invoke(node); ContextRequested?.Invoke(node, p); }
        e.Handled = true;
    }
    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Enter && selected is not null) { e.Handled = true; await (EnterNode?.Invoke(selected) ?? Task.CompletedTask); return; }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        var current = selected is null ? default : bounds.GetValueOrDefault(selected);
        var from = new Point(current.X + current.Width / 2, current.Y + current.Height / 2);
        double best = double.PositiveInfinity; MapTile? target = null;
        foreach (var tile in layout.Tiles)
        {
            double dx = tile.Bounds.X + tile.Bounds.Width / 2 - from.X, dy = tile.Bounds.Y + tile.Bounds.Height / 2 - from.Y;
            bool valid = e.Key switch { Key.Left => dx < -.1, Key.Right => dx > .1, Key.Up => dy < -.1, _ => dy > .1 };
            if (!valid) continue;
            var score = e.Key is Key.Left or Key.Right ? dx * dx + dy * dy * 4 : dy * dy + dx * dx * 4;
            if (score < best) { best = score; target = tile; }
        }
        if (target is not null) { Select(target.Node); Selected?.Invoke(target.Node); }
        e.Handled = true;
    }
}
