namespace Canopy.Core;

public readonly record struct MapRect(double X, double Y, double Width, double Height)
{
    public double Area => Math.Max(0, Width) * Math.Max(0, Height);
    public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}
public sealed record MapTile(DiskNode Node, MapRect Bounds, int Depth, bool IsGroup, long Bytes, CushionSurface Surface, double RidgeHeight = 0,
    long GroupedFiles = 0, string? GroupCategory = null, bool IsCollapsedFolder = false);
public sealed record MapFrame(DiskNode Node, MapRect Bounds, int Depth);
public sealed record MapLayout(IReadOnlyList<MapTile> Tiles, IReadOnlyList<MapFrame> Frames);

public static class TreemapLayout
{
    private const double FolderPixelArea = 64, ChildPixelArea = 4;
    private readonly record struct Child(DiskNode Node, long Bytes, long GroupedFiles = 0, string? Category = null);

    public static MapLayout Build(DiskNode root, ViewIndex index, double width, double height, SortMode sort,
        CancellationToken token, double cushionHeight = 1, double cushionScale = .75, bool pixelVisibleOnly = false,
        bool groupTinyFiles = false, bool collapseFolders = false)
    {
        var tiles = new List<MapTile>();
        var frames = new List<MapFrame>();
        if (width <= 0 || height <= 0) return new MapLayout(tiles, frames);
        double tinyLimit = groupTinyFiles ? 2d * index.Weight(root) / (width * height) : 0;
        double childDetailLimit = ChildPixelArea * index.Weight(root) / (width * height);
        var pending = new Stack<(DiskNode Node, MapRect Bounds, int Depth, CushionSurface Surface, double Height)>();
        pending.Push((root, new MapRect(0, 0, width, height), 0, default, cushionHeight));
        while (pending.TryPop(out var work))
        {
            token.ThrowIfCancellationRequested();
            var (parent, rect, depth, surface, heightAtLevel) = work;
            if (pixelVisibleOnly && !HasPixel(rect)) continue;
            frames.Add(new MapFrame(parent, rect, depth));
            // A folder waiting to be read can occupy its known area in the live preview.
            if (parent.Children.Length == 0 && !parent.EnumerationFinished && index.Weight(parent) > 0)
            { tiles.Add(new MapTile(parent, rect, depth, true, index.Weight(parent), surface)); continue; }
            if (collapseFolders && !ReferenceEquals(parent, root) && CanCollapse(parent, rect, index, childDetailLimit, token))
            {
                tiles.Add(new MapTile(parent.Identity, rect, depth, true, index.Weight(parent), surface,
                    GroupedFiles: index.Matches(parent), IsCollapsedFolder: true));
                continue;
            }
            var children = LayoutChildren(parent, index, tinyLimit, token);
            var nodes = sort switch
            {
                SortMode.Name => children.OrderBy(n => n.Node.Name, StringComparer.OrdinalIgnoreCase),
                SortMode.ModifiedNewest => children.OrderByDescending(n => n.Node.ModifiedUtc),
                SortMode.SizeAscending => children.OrderBy(n => n.Bytes),
                _ => children.OrderByDescending(n => n.Bytes)
            };
            var ordered = nodes.ToArray();
            if (ordered.Length == 0) continue;
            var placements = Partition(ordered.Select(n => (double)n.Bytes).ToArray(), rect);
            double childHeight = heightAtLevel * cushionScale;
            for (int i = ordered.Length - 1; i >= 0; --i)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                var child = ordered[i]; var n = child.Node; var r = placements[i];
                // Every child participates in layout. Only rectangles without a pixel center
                // are omitted from this render's storage; zooming recomputes their geometry.
                if (pixelVisibleOnly && !HasPixel(r)) continue;
                var childSurface = surface.AddRidge(r, childHeight);
                if (child.GroupedFiles > 0)
                {
                    tiles.Add(new MapTile(parent.Identity, r, depth + 1, true, child.Bytes, childSurface, GroupedFiles: child.GroupedFiles, GroupCategory: child.Category));
                    continue;
                }
                if (n.IsDirectory) pending.Push((n, r, depth + 1, childSurface, childHeight));
                else tiles.Add(new MapTile(n, r, depth + 1, false, child.Bytes, childSurface, childHeight));
            }
        }
        return new MapLayout(tiles, frames);
    }

    private static bool CanCollapse(DiskNode folder, MapRect bounds, ViewIndex index, double childDetailLimit, CancellationToken token)
    {
        // Keep individually deleted blocks visible inside a partially deleted folder.
        if (folder.HasDeletedDescendants && !folder.IsDeleted) return false;
        if (bounds.Area <= FolderPixelArea) return true;
        if (index.Matches(folder) * ChildPixelArea < bounds.Area) return false;
        int visited = 0;
        foreach (var child in folder.Children)
        {
            if ((visited++ & 1023) == 0) token.ThrowIfCancellationRequested();
            // A child folder bounds the size of every file below it, so this check
            // can stop here without traversing or sorting the deeper subtree.
            if (index.Weight(child) > childDetailLimit) return false;
        }
        return true;
    }

    private static IEnumerable<Child> LayoutChildren(DiskNode parent, ViewIndex index, double tinyLimit, CancellationToken token)
    {
        // Pool tiny siblings by material before sorting. Exact weights still enter the partition.
        Dictionary<string, (long Bytes, long Count)>? groups = null;
        int visited = 0;
        foreach (var node in parent.Children)
        {
            if ((visited++ & 1023) == 0) token.ThrowIfCancellationRequested();
            long weight = index.Weight(node);
            if (weight <= 0) continue;
            if (weight > tinyLimit || node.IsDirectory || node.IsDeleted) { yield return new(node, weight); continue; }
            groups ??= new();
            string category = FileKinds.Category(node);
            var group = groups.GetValueOrDefault(category);
            groups[category] = (group.Bytes + weight, group.Count + 1);
        }
        if (groups is not null)
            foreach (var (category, (bytes, count)) in groups) yield return new(parent, bytes, count, category);
    }

    private static bool HasPixel(MapRect r) => Math.Ceiling(r.X + r.Width - .5) > Math.Ceiling(r.X - .5) &&
        Math.Ceiling(r.Y + r.Height - .5) > Math.Ceiling(r.Y - .5);

    // Bruls/Huizing/van Wijk row packing with a fixed row direction within each
    // folder and a target aspect ratio of 2.5:1.
    public static MapRect[] Partition(double[] weights, MapRect bounds)
    {
        var output = new MapRect[weights.Length];
        if (weights.Length == 0 || bounds.Area <= 0) return output;
        double sum = weights.Sum();
        if (sum <= 0 || !double.IsFinite(sum)) return output;
        var areas = weights.Select(w => Math.Max(0, w) / sum * bounds.Area).ToArray();
        const double ratio = 2.5;
        bool vertical = bounds.Width >= bounds.Height;
        double side = vertical ? bounds.Height : bounds.Width;
        if (side <= 1e-12) return output;
        var box = bounds;
        int start = 0;
        while (start < areas.Length)
        {
            int end = start + 1;
            double rowSum = areas[start], min = areas[start], max = areas[start];
            double worst = Worst(rowSum, min, max, side, ratio);
            while (end < areas.Length)
            {
                var next = areas[end];
                double ns = rowSum + next, nmin = Math.Min(min, next), nmax = Math.Max(max, next);
                double score = Worst(ns, nmin, nmax, side, ratio);
                if (score > worst) break;
                rowSum = ns; min = nmin; max = nmax; worst = score; end++;
            }
            double thickness = Math.Min(vertical ? box.Width : box.Height, rowSum / side);
            double cursor = vertical ? box.Y : box.X;
            for (int i = start; i < end; i++)
            {
                double span = thickness > 0 ? areas[i] / thickness : 0;
                if (i == end - 1) span = Math.Max(0, (vertical ? box.Y + box.Height : box.X + box.Width) - cursor);
                output[i] = vertical ? new MapRect(box.X, cursor, thickness, span) : new MapRect(cursor, box.Y, span, thickness);
                cursor += span;
            }
            box = vertical ? new MapRect(box.X + thickness, box.Y, Math.Max(0, box.Width - thickness), box.Height)
                : new MapRect(box.X, box.Y + thickness, box.Width, Math.Max(0, box.Height - thickness));
            start = end;
        }
        return output;
    }
    private static double Worst(double sum, double min, double max, double side, double ratio) =>
        sum <= 0 || min <= 0 ? double.PositiveInfinity : Math.Max(side * side * max / (sum * sum * ratio), sum * sum * ratio / (side * side * min));
}
