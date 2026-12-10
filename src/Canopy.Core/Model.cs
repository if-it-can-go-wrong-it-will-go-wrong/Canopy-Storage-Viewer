using System.Globalization;

namespace Canopy.Core;

public sealed class DiskNode
{
    // Preview directories carry stable geometry; file records are shared with the scan.
    public DiskNode? Source { get; init; }
    public DiskNode Identity => Source ?? this;
    public required string Name { get; set; }
    private DiskNode? parent;
    public DiskNode? Parent { get => parent; init => parent = value; }
    internal FileIdentity IdentityOnDisk;
    internal long UnsharedAllocation;
    internal int ScanErrorCount;
    internal void AttachTo(DiskNode directory, string name) { parent = directory; Name = name; }
    public bool IsDirectory { get; init; }
    public FileAttributes Attributes { get; init; }
    public DateTime ModifiedUtc { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DiskNode[] Children = [];
    public long LogicalBytes;
    public long AllocatedBytes;
    public long FileCount;
    public long DirectoryCount;
    public long UnknownAllocationCount;
    public bool IsLink { get; init; }
    public bool IsDuplicateLink { get; set; }
    public bool IsDeleted { get; set; }
    public bool HasDeletedDescendants { get; set; }
    public bool IsSystemLocation { get; set; }
    public bool IsRecycleBin { get; set; }
    public bool EnumerationFinished;
    public string? Issue;
    public string FullPath
    {
        get
        {
            var parts = new Stack<string>();
            var n = this;
            while (n.Parent is not null) { parts.Push(n.Name); n = n.Parent; }
            var path = n.Name;
            while (parts.TryPop(out var part)) path = Path.Combine(path, part);
            return path;
        }
    }
    public string Extension => IsDirectory ? "" : Path.GetExtension(Name).ToLowerInvariant();
    public long Weight(SizeMetric metric) => Math.Max(0, metric == SizeMetric.Logical ? LogicalBytes : AllocatedBytes);
    public IEnumerable<DiskNode> Walk()
    {
        var stack = new Stack<DiskNode>();
        stack.Push(this);
        while (stack.TryPop(out var n))
        {
            yield return n;
            for (var i = n.Children.Length - 1; i >= 0; --i) stack.Push(n.Children[i]);
        }
    }
}

public enum SizeMetric { Logical, Allocated }
public enum SortMode { SizeDescending, SizeAscending, Name, ModifiedNewest }
public sealed record ScanIssue(string Path, string Message);
public sealed record VolumeInfo(string Path, string Label, string Format, string Kind, long TotalBytes, long FreeBytes, long AvailableBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? UsedBytes * 100d / TotalBytes : 0;
}
public sealed record ScanProgress(long Files, long Directories, long LogicalBytes, long Errors, string CurrentPath, TimeSpan Elapsed)
{
    public bool Refining { get; init; }
    public long RefinedDirectories { get; init; }
    public long RefinementDirectories { get; init; }
}
public sealed class ScanResult
{
    public required DiskNode Root { get; init; }
    public required DateTime StartedUtc { get; init; }
    public required TimeSpan Elapsed { get; init; }
    public VolumeInfo? Volume { get; set; }
    public bool Cancelled { get; init; }
    public bool MemoryLimited { get; init; }
    public bool FromSnapshot { get; set; }
    public bool HasDeletedItems { get; set; }
    public long IssueCount { get; init; }
    public long LinkCount { get; init; }
    public long DuplicateLinkCount { get; init; }
    public long UnknownIdentityCount { get; init; }
    public TimeSpan DiscoveryElapsed { get; init; }
    public long RefinementDirectoryCount { get; init; }
    public long NativeDirectoryCount { get; init; }
    public long FallbackDirectoryCount { get; init; }
    public IReadOnlyList<ScanIssue> Issues { get; init; } = [];
    public bool IsVolumeRoot => Paths.Equal(Root.FullPath, Path.GetPathRoot(Root.FullPath));
}

public static class Display
{
    public static CultureInfo Culture => UiText.Culture;
    public static string Bytes(long value)
    {
        if (value < 0) return UiText.T("невідомо");
        string[] units = UiText.IsEnglish ? ["B", "KiB", "MiB", "GiB", "TiB", "PiB"] : ["Б", "КіБ", "МіБ", "ГіБ", "ТіБ", "ПіБ"];
        double n = value; var i = 0;
        while (n >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
        return n.ToString(i == 0 ? "N0" : n >= 100 ? "N1" : "N2", Culture) + " " + units[i];
    }
    public static string Count(long value) => value.ToString("N0", Culture);
    public static string Duration(TimeSpan t) => t.TotalMinutes >= 1 ? UiText.F("{0} хв {1} с", (int)t.TotalMinutes, t.Seconds) : UiText.F("{0:0.00} с", t.TotalSeconds);
    public static bool TryBytes(string text, out long bytes)
    {
        bytes = 0;
        text = text.Trim().Replace(',', '.').ToLowerInvariant();
        if (text.Length == 0) return true;
        int i = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.')) i++;
        if (!double.TryParse(text[..i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n) || n < 0) return false;
        double factor = text[i..].Trim() switch
        {
            "" or "b" or "б" => 1,
            "k" or "kb" or "kib" or "кіб" or "кб" => 1024,
            "m" or "mb" or "mib" or "міб" or "мб" => 1024 * 1024,
            "g" or "gb" or "gib" or "гіб" or "гб" => 1024d * 1024 * 1024,
            "t" or "tb" or "tib" or "тіб" or "тб" => 1024d * 1024 * 1024 * 1024,
            _ => -1
        };
        if (factor < 0 || n * factor >= long.MaxValue) return false;
        bytes = (long)(n * factor); return true;
    }
}

public static class Paths
{
    public static string Normalize(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Вкажіть повний шлях, наприклад C:\\ або \\\\server\\share.");
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            throw new ArgumentException("Використайте звичайний шлях до диска або мережевої папки.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    public static bool Equal(string? a, string? b) => string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    public static bool IsWithin(string path, string root) => Equal(path, root) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    public static string Extended(string path) => path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    public static bool IsSafeName(string name) => name.Length > 0 && name is not "." and not ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    public static void ValidateMutation(DiskNode node, ScanResult scan) => MutationTarget.Capture(node, scan);

    internal static string MutationPath(DiskNode node, ScanResult scan)
    {
        if (node.IsDeleted || node.Identity.IsDeleted) throw new InvalidOperationException("Цей об’єкт уже видалено. Перескануйте, щоб оновити дані.");
        if (scan.FromSnapshot) throw new InvalidOperationException("Збережений знімок доступний лише для перегляду. Спочатку перескануйте папку.");
        var path = Path.GetFullPath(node.FullPath);
        var root = Path.GetFullPath(scan.Root.FullPath);
        if (node.Parent is null || Equal(path, root) || !IsWithin(path, root) || Equal(path, Path.GetPathRoot(path)))
            throw new InvalidOperationException("Корінь сканування або диск не можна видаляти чи перейменовувати.");
        foreach (var protectedPath in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            if (!string.IsNullOrEmpty(protectedPath) && (Equal(path, protectedPath) || IsWithin(protectedPath, path)))
                throw new InvalidOperationException("Ця папка захищена від видалення в Canopy.");
        // Do not operate through an ancestor replaced by a junction after scanning.
        for (var p = Path.GetDirectoryName(path); p is not null; p = Path.GetDirectoryName(p))
        {
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Шлях проходить через посилання. Відкрийте цільову папку безпосередньо й перескануйте.");
        }
        return path;
    }
}
