using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Canopy.Core;

public static class Snapshot
{
    private sealed record Header(int Version, string Root, DateTime StartedUtc, double ElapsedSeconds, VolumeInfo? Volume,
        bool Cancelled, long IssueCount, long LinkCount, long DuplicateLinkCount, long NativeDirectoryCount, long FallbackDirectoryCount,
        long UnknownIdentityCount, long NodeCount, bool MemoryLimited = false, double DiscoverySeconds = 0, long RefinementDirectoryCount = 0);
    private sealed record Row(int Parent, string Name, bool Directory, long Logical, long Allocated, long Files, long Directories,
        long Unknown, int Attributes, DateTime Modified, DateTime Created, bool Link, bool Duplicate, bool Finished, string? Issue, bool Deleted = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ulong IdLow = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ulong IdHigh = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Unshared = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ScanErrors = 0);
    public static void Save(ScanResult result, string filename, CancellationToken token = default) => Save(result, filename, token, false);
    internal static bool SaveCheckpoint(ScanResult result, string filename, CancellationToken token) => Save(result, filename, token, true);
    internal const long MaxCheckpointBytes = 256L * 1024 * 1024;
    private static bool Save(ScanResult result, string filename, CancellationToken token, bool checkpoint)
    {
        var temp = filename + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = File.Create(temp))
            using (var zip = new GZipStream(stream, CompressionLevel.Fastest))
            using (var writer = new StreamWriter(zip, new UTF8Encoding(false)))
            {
                writer.WriteLine(JsonSerializer.Serialize(new Header(checkpoint ? 2 : 1, result.Root.FullPath, result.StartedUtc, result.Elapsed.TotalSeconds,
                    result.Volume, result.Cancelled, result.IssueCount, result.LinkCount, result.DuplicateLinkCount,
                    result.NativeDirectoryCount, result.FallbackDirectoryCount, result.UnknownIdentityCount,
                    checked(result.Root.FileCount + result.Root.DirectoryCount + 1), result.MemoryLimited,
                    result.DiscoveryElapsed.TotalSeconds, result.RefinementDirectoryCount)));
                var ids = new Dictionary<DiskNode, int>();
                int id = 0;
                foreach (var n in result.Root.Walk())
                {
                    token.ThrowIfCancellationRequested();
                    if (n.IsDirectory) ids.Add(n, id);
                    id++;
                    writer.WriteLine(JsonSerializer.Serialize(new Row(n.Parent is null ? -1 : ids[n.Parent], n.Name, n.IsDirectory,
                        n.LogicalBytes, n.AllocatedBytes, n.FileCount, n.DirectoryCount, n.UnknownAllocationCount, (int)n.Attributes,
                        n.ModifiedUtc, n.CreatedUtc, n.IsLink, n.IsDuplicateLink, n.EnumerationFinished, n.Issue, n.IsDeleted,
                        checkpoint ? n.IdentityOnDisk.Low : 0, checkpoint ? n.IdentityOnDisk.High : 0,
                        checkpoint ? n.UnsharedAllocation : 0, checkpoint ? n.ScanErrorCount : 0)));
                }
            }
            token.ThrowIfCancellationRequested();
            if (checkpoint && new FileInfo(temp).Length > MaxCheckpointBytes) return false;
            File.Move(temp, filename, true);
            return true;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static ScanResult Load(string filename, CancellationToken token = default) => Load(filename, token, false);
    internal static ScanResult LoadCheckpoint(string filename, CancellationToken token) => Load(filename, token, true);
    private static ScanResult Load(string filename, CancellationToken token, bool checkpoint)
    {
        using var file = File.OpenRead(filename);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(zip, Encoding.UTF8);
        string? ReadBounded()
        {
            var b = new StringBuilder();
            while (true)
            {
                int c = reader.Read();
                if (c < 0) return b.Length == 0 ? null : b.ToString();
                if (c == '\n') return b.ToString();
                if (b.Length >= 65536) throw new InvalidDataException("Завеликий запис у знімку.");
                b.Append((char)c);
            }
        }
        var h = JsonSerializer.Deserialize<Header>(ReadBounded() ?? "") ?? throw new InvalidDataException("Порожній знімок.");
        if (h.Version != (checkpoint ? 2 : 1) || h.NodeCount < 1 || h.NodeCount > 5_000_000 || !double.IsFinite(h.ElapsedSeconds) || h.ElapsedSeconds < 0 || h.ElapsedSeconds > TimeSpan.MaxValue.TotalSeconds ||
            !double.IsFinite(h.DiscoverySeconds) || h.DiscoverySeconds < 0 || h.DiscoverySeconds > h.ElapsedSeconds || h.RefinementDirectoryCount < 0)
            throw new InvalidDataException("Непідтримуваний або пошкоджений знімок.");
        var normalizedRoot = Paths.Normalize(h.Root);
        var nodes = new List<DiskNode>();
        var children = new Dictionary<DiskNode, List<DiskNode>>();
        long metadataBudget = checkpoint ? MemoryPolicy.MetadataBudget(MemoryPolicy.AvailableBytes) : long.MaxValue;
        while (ReadBounded() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (nodes.Count >= 5_000_000) throw new InvalidDataException("Ліміт знімка: 5 млн елементів.");
            var r = JsonSerializer.Deserialize<Row>(line) ?? throw new InvalidDataException("Пошкоджений запис.");
            if (r.Logical < 0 || r.Allocated < 0 || r.Unknown < 0 || r.Files < 0 || r.Directories < 0 || r.Unshared < 0 || r.ScanErrors < 0 ||
                (nodes.Count == 0 ? r.Parent != -1 || !r.Directory || !Paths.Equal(r.Name, normalizedRoot) :
                 r.Parent < 0 || r.Parent >= nodes.Count || !nodes[r.Parent].IsDirectory || !Paths.IsSafeName(r.Name)))
                throw new InvalidDataException("Некоректна структура знімка.");
            metadataBudget -= 288L + r.Name.Length * 2L;
            if (metadataBudget < 0) throw new InvalidDataException("Знімок перевищує бюджет пам’яті.");
            var parent = nodes.Count == 0 ? null : nodes[r.Parent];
            var node = new DiskNode { Name = r.Name, Parent = parent, IsDirectory = r.Directory, LogicalBytes = r.Logical,
                AllocatedBytes = r.Allocated, FileCount = r.Files, DirectoryCount = r.Directories, UnknownAllocationCount = r.Unknown,
                Attributes = (FileAttributes)r.Attributes, ModifiedUtc = r.Modified, CreatedUtc = r.Created,
                IsLink = r.Link, IsDuplicateLink = r.Duplicate, EnumerationFinished = r.Finished, Issue = r.Issue, IsDeleted = r.Deleted || parent?.IsDeleted == true };
            SystemFiles.Initialize(node);
            if (checkpoint)
            {
                node.IdentityOnDisk = new FileIdentity(r.IdLow, r.IdHigh);
                node.UnsharedAllocation = r.Unshared;
                node.ScanErrorCount = r.ScanErrors;
            }
            if (parent is not null) children[parent].Add(node);
            if (node.IsDirectory) children[node] = [];
            nodes.Add(node);
        }
        if (nodes.Count == 0 || nodes.Count != h.NodeCount) throw new InvalidDataException("Знімок порожній або незавершений.");
        foreach (var (node, list) in children) node.Children = list.ToArray();
        // Recompute aggregates: untrusted files cannot inject inconsistent folder totals.
        for (int i = nodes.Count - 1; i >= 0; --i)
        {
            var n = nodes[i];
            if (!n.IsDirectory) { n.FileCount = 1; n.DirectoryCount = 0; continue; }
            n.HasDeletedDescendants = n.Children.Any(c => c.IsDeleted || c.HasDeletedDescendants);
            checked
            {
                n.LogicalBytes = n.Children.Sum(c => c.LogicalBytes);
                n.AllocatedBytes = n.Children.Sum(c => c.AllocatedBytes);
                n.FileCount = n.Children.Sum(c => c.FileCount);
                n.DirectoryCount = n.Children.Sum(c => c.DirectoryCount + (c.IsDirectory ? 1 : 0));
                n.UnknownAllocationCount = n.Children.Sum(c => c.UnknownAllocationCount);
            }
        }
        return new ScanResult { Root = nodes[0], StartedUtc = h.StartedUtc, Elapsed = TimeSpan.FromSeconds(h.ElapsedSeconds), Volume = h.Volume,
            DiscoveryElapsed = TimeSpan.FromSeconds(h.DiscoverySeconds), RefinementDirectoryCount = h.RefinementDirectoryCount,
            Cancelled = h.Cancelled, MemoryLimited = h.MemoryLimited, FromSnapshot = !checkpoint, HasDeletedItems = nodes.Any(n => n.IsDeleted), IssueCount = h.IssueCount, LinkCount = h.LinkCount, DuplicateLinkCount = h.DuplicateLinkCount,
            NativeDirectoryCount = h.NativeDirectoryCount, FallbackDirectoryCount = h.FallbackDirectoryCount, UnknownIdentityCount = h.UnknownIdentityCount,
            Issues = nodes.Where(n => n.Issue is not null && !n.IsLink).Take(2000).Select(n => new ScanIssue(n.FullPath, n.Issue!)).ToArray() };
    }
    public static void ExportCsv(DiskNode root, ViewIndex index, string filename, CancellationToken token = default)
    {
        static string Quote(string s)
        {
            if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        using var writer = new StreamWriter(filename, false, new UTF8Encoding(true));
        writer.WriteLine("Path,Type,LogicalBytes,AllocatedBytes,AllocationUnknown,VisibleBytes,Files,ModifiedUtc,Status");
        foreach (var n in root.Walk())
        {
            token.ThrowIfCancellationRequested();
            if (!index.Visible(n)) continue;
            writer.WriteLine($"{Quote(n.FullPath)},{(n.IsDirectory ? "Directory" : "File")},{n.LogicalBytes},{n.AllocatedBytes},{n.UnknownAllocationCount},{index.Weight(n)},{n.FileCount},{n.ModifiedUtc:O},{Quote(n.IsDeleted ? "Deleted" : n.Issue ?? "")}");
        }
    }
}
