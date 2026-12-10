using System.Windows.Media.Imaging;
using Canopy.Core;

namespace Canopy.App;

public sealed partial class TreemapControl
{
    private sealed record CachedMap(MapLayout Layout, CushionRaster Raster, BitmapSource Bitmap, Dictionary<DiskNode, MapRect> Bounds, MapRect[] RecycleAreas, string Backend);
    private readonly SessionCache<RenderKey, CachedMap> navigationCache = new(MemoryPolicy.MapCacheBudget, 4, TimeSpan.FromMinutes(5));
    internal int CacheHits { get; private set; }
    internal int RasterBuilds { get; private set; }
    internal void TrimNavigationCache() => navigationCache.TrimExpired();
    internal void ClearNavigationCache() => navigationCache.Clear();
    private void CacheCurrentMap(RenderKey key)
    {
        if (raster is null || bitmap is null) return;
        long bytes = raster.Pixels.LongLength * 12 + layout.Tiles.Count * 144L + layout.Frames.Count * 64L + bounds.Count * 72L + recycleAreas.Length * 32L;
        navigationCache.Set(key, new(layout, raster, bitmap, bounds, recycleAreas, RenderBackend), bytes);
    }
    // Find only the next directory level below the currently displayed map.
    internal DiskNode? FolderInView(DiskNode? node)
    {
        if (node is null || Root is null || node.IsDeleted || ReferenceEquals(node, Root)) return null;
        node = node.Identity;
        while (node.Parent is not null && !ReferenceEquals(node.Parent.Identity, Root.Identity)) node = node.Parent;
        return node.Parent?.Identity == Root.Identity && node.IsDirectory && !node.IsDeleted ? node : null;
    }
}
