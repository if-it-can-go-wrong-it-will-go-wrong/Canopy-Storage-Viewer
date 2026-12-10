using System.IO.Enumeration;

namespace Canopy.Core;

public sealed record FilterSpec
{
    public string Search { get; init; } = "";
    public string Include { get; init; } = "";
    public string Exclude { get; init; } = "";
    public long MinBytes { get; init; }
    public long? MaxBytes { get; init; }
    public DateTime? ModifiedAfterUtc { get; init; }
    public DateTime? ModifiedBeforeUtc { get; init; }
    public bool HideHidden { get; init; }
    public string? Category { get; init; }
    public string? Extension { get; init; }
    public bool IsActive => Search.Length > 0 || Include.Length > 0 || Exclude.Length > 0 || MinBytes > 0 ||
        MaxBytes.HasValue || ModifiedAfterUtc.HasValue || ModifiedBeforeUtc.HasValue || HideHidden || Category is not null || Extension is not null;
}

public sealed class ViewIndex
{
    private readonly Dictionary<DiskNode, (long Bytes, long Matches)>? values;
    public SizeMetric Metric { get; }
    public FilterSpec Filter { get; }
    public bool Filtered => Filter.IsActive;
    private ViewIndex(SizeMetric metric, FilterSpec filter, Dictionary<DiskNode, (long, long)>? values)
    { Metric = metric; Filter = filter; this.values = values; }
    public long Weight(DiskNode n) => values is null ? n.Weight(Metric) : values.GetValueOrDefault(n).Bytes;
    public long Matches(DiskNode n) => values is null ? n.FileCount : values.GetValueOrDefault(n).Matches;
    public bool Visible(DiskNode n) => values is null || Matches(n) > 0;

    public static ViewIndex Build(DiskNode root, SizeMetric metric, FilterSpec filter, CancellationToken token)
    {
        if (!filter.IsActive) return new ViewIndex(metric, filter, null);
        var values = new Dictionary<DiskNode, (long Bytes, long Matches)>();
        // Backslash escapes wildcard syntax in MatchesSimpleExpression. Match paths with '/'.
        string search = filter.Search.Replace('\\', '/');
        string[] include = filter.Include.Replace('\\', '/').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] exclude = filter.Exclude.Replace('\\', '/').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        static bool Matches(string mask, DiskNode node, string relative) =>
            FileSystemName.MatchesSimpleExpression(mask, node.Name, true) ||
            FileSystemName.MatchesSimpleExpression(mask.AsSpan().TrimStart('/'), relative.AsSpan().TrimStart('/'), true);

        var stack = new Stack<(DiskNode Node, string Relative, bool Visited)>();
        stack.Push((root, "", false));
        while (stack.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            var (node, relative, visited) = item;
            if (node.IsDirectory)
            {
                if (visited)
                {
                    long size = 0, count = 0;
                    foreach (var child in node.Children)
                        if (values.TryGetValue(child, out var v)) { size += v.Bytes; count += v.Matches; }
                    values[node] = (size, count);
                    continue;
                }
                if ((node != root && filter.HideHidden && (node.Attributes & FileAttributes.Hidden) != 0) ||
                    exclude.Any(p => Matches(p, node, relative))) continue;
                stack.Push((node, relative, true));
                foreach (var child in node.Children) stack.Push((child, relative + "/" + child.Name, false));
            }
            else
            {
                var size = node.Weight(metric);
                bool matched = (!filter.HideHidden || (node.Attributes & FileAttributes.Hidden) == 0) &&
                    (search.Length == 0 || relative.Contains(search, StringComparison.OrdinalIgnoreCase)) &&
                    (include.Length == 0 || include.Any(p => Matches(p, node, relative))) &&
                    !exclude.Any(p => Matches(p, node, relative)) &&
                    size >= filter.MinBytes && (!filter.MaxBytes.HasValue || size <= filter.MaxBytes.Value) &&
                    (!filter.ModifiedAfterUtc.HasValue || node.ModifiedUtc >= filter.ModifiedAfterUtc.Value) &&
                    (!filter.ModifiedBeforeUtc.HasValue || node.ModifiedUtc < filter.ModifiedBeforeUtc.Value) &&
                    (filter.Category is null || FileKinds.MatchesCategory(node, filter.Category)) &&
                    (filter.Extension is null || string.Equals(node.Extension, filter.Extension, StringComparison.OrdinalIgnoreCase));
                if (matched) values[node] = (size, 1);
            }
        }
        return new ViewIndex(metric, filter, values);
    }
}

public static class FileKinds
{
    public static readonly (string Key, string Color, string[] Extensions)[] Groups =
    [
        ("Відео", "#5E8FFF", [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".mts", ".braw"]),
        ("Зображення", "#B788F9", [".png", ".jpg", ".jpeg", ".gif", ".webp", ".tif", ".tiff", ".psd", ".raw", ".heic", ".exr", ".svg"]),
        ("Аудіо", "#E6AD61", [".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".aiff"]),
        ("Архіви", "#FF8B62", [".zip", ".7z", ".rar", ".gz", ".tar", ".iso", ".cab", ".bak"]),
        ("Документи", "#64CCB0", [".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".csv", ".odt", ".cs", ".js", ".ts", ".tsx", ".py", ".cpp", ".h", ".json", ".html", ".css"]),
        ("Програми", "#6CBACE", [".exe", ".dll", ".sys", ".msi", ".pdb", ".so", ".dylib", ".lib"]),
        (SystemFiles.Category, "#E784A5", []),
        (RecycleBinFiles.Category, "#77808B", []),
        ("Інше", "#8E9BB2", [])
    ];
    private static readonly Dictionary<string, string> categories = Groups.SelectMany(g => g.Extensions.Select(e => (e, g.Key)))
        .ToDictionary(x => x.e, x => x.Key, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> legacyDevelopment = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".js", ".ts", ".tsx", ".py", ".cpp", ".h", ".json", ".html", ".css", ".blend", ".fbx", ".stl", ".obj", ".unity", ".uasset" };
    public static string Category(string extension) => categories.GetValueOrDefault(extension, "Інше");
    public static string Category(DiskNode node) => node.IsRecycleBin ? RecycleBinFiles.Category : SystemFiles.IsSystem(node) ? SystemFiles.Category :
        categories.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Path.GetExtension(node.Name.AsSpan()), out var category) ? category : "Інше";
    public static bool MatchesCategory(DiskNode node, string category) => category == "Розробка / 3D"
        ? legacyDevelopment.Contains(node.Extension)
        : Category(node) == category;
    public static string Color(string category) => Groups.FirstOrDefault(x => x.Key == category).Color ?? "#8E9BB2";
}

public sealed record TypeStat(string Extension, string Category, long Bytes, long Files);
public static class Statistics
{
    internal const int LargestFileLimit = 100;

    public static List<DiskNode> Largest(DiskNode root, ViewIndex index, CancellationToken token)
    {
        var largest = new PriorityQueue<DiskNode, long>();
        foreach (var node in root.Walk())
        {
            token.ThrowIfCancellationRequested();
            if (node.IsDirectory || !index.Visible(node)) continue;
            if (largest.Count < LargestFileLimit) largest.Enqueue(node, index.Weight(node));
            else largest.EnqueueDequeue(node, index.Weight(node));
        }
        return largest.UnorderedItems.Select(x => x.Element).OrderByDescending(index.Weight).ToList();
    }
    public static (List<TypeStat> Types, List<DiskNode> Largest) Collect(DiskNode root, ViewIndex index, CancellationToken token, bool groupExtensions = true)
    {
        var types = new Dictionary<(string Extension, string Category), (long Bytes, long Files)>();
        var largest = new PriorityQueue<DiskNode, long>();
        foreach (var node in root.Walk())
        {
            token.ThrowIfCancellationRequested();
            if (node.IsDirectory || !index.Visible(node)) continue;
            var ext = groupExtensions ? node.Extension : "";
            var key = (ext, FileKinds.Category(node));
            var w = index.Weight(node);
            var previous = types.GetValueOrDefault(key);
            types[key] = (previous.Bytes + w, previous.Files + 1);
            largest.Enqueue(node, w);
            if (largest.Count > LargestFileLimit) largest.Dequeue();
        }
        return (types.Select(t => new TypeStat(t.Key.Extension, t.Key.Category, t.Value.Bytes, t.Value.Files)).OrderByDescending(t => t.Bytes).ToList(),
            largest.UnorderedItems.Select(x => x.Element).OrderByDescending(index.Weight).ToList());
    }
}
