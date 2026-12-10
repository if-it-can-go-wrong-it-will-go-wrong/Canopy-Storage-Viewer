namespace Canopy.Core;

// Prepare against the in-memory tree, then commit only once the replacement scan
// succeeded and the user is still looking at the same folder.
internal sealed class BranchRefresh
{
    private readonly DiskNode previous, replacement, parent;
    private readonly DiskNode[] siblings;
    private readonly List<(DiskNode Node, bool Duplicate)> links = [];
    private readonly Dictionary<DiskNode, long> allocationDeltas = [];
    private readonly ScanResult updated;

    public DiskNode Folder => replacement;

    public BranchRefresh(ScanResult existing, DiskNode previous, ScanResult fresh, CancellationToken token)
    {
        this.previous = previous;
        parent = previous.Parent ?? throw new ArgumentException("A root scan cannot be spliced into itself.");
        if (fresh.Cancelled || !fresh.Root.EnumerationFinished || !Paths.Equal(fresh.Root.FullPath, previous.FullPath))
            throw new ArgumentException("The replacement scan must have read the selected folder.");

        replacement = fresh.Root;
        replacement.AttachTo(parent, previous.Name);
        siblings = (DiskNode[])parent.Children.Clone();
        int slot = Array.IndexOf(siblings, previous);
        if (slot < 0) throw new InvalidOperationException("The previous folder is no longer in the tree.");
        siblings[slot] = replacement;

        var affected = new HashSet<FileIdentity>();
        long removedIssues = 0, removedLinks = 0, removedDuplicates = 0, removedUnknownIds = 0;
        foreach (var node in previous.Walk())
        {
            token.ThrowIfCancellationRequested();
            removedIssues += node.ScanErrorCount;
            if (node.IsLink) removedLinks++;
            if (node.IsDuplicateLink) removedDuplicates++;
            if (!node.IsDirectory && !node.IsLink && node.IdentityOnDisk != default) affected.Add(node.IdentityOnDisk);
            else if (!node.IsDirectory && !node.IsLink) removedUnknownIds++;
        }
        foreach (var node in replacement.Walk())
        {
            token.ThrowIfCancellationRequested();
            SystemFiles.Initialize(node);
            if (!node.IsDirectory && !node.IsLink && node.IdentityOnDisk != default) affected.Add(node.IdentityOnDisk);
        }

        long duplicates = existing.DuplicateLinkCount - removedDuplicates + fresh.DuplicateLinkCount;
        if (affected.Count > 0)
        {
            var seen = new HashSet<FileIdentity>();
            // Account for cached paths first. If the old winner disappeared, promote a
            // surviving hard link using the allocation recorded during its own scan.
            foreach (var node in WalkExcept(existing.Root, previous).Concat(replacement.Walk()))
            {
                token.ThrowIfCancellationRequested();
                if (node.IsDirectory || node.IsLink || !affected.Contains(node.IdentityOnDisk)) continue;
                bool duplicate = !seen.Add(node.IdentityOnDisk);
                if (duplicate == node.IsDuplicateLink) continue;
                links.Add((node, duplicate)); duplicates += duplicate ? 1 : -1;
                long delta = duplicate ? -node.AllocatedBytes : node.UnsharedAllocation;
                for (var directory = node.Parent; directory is not null; directory = directory.Parent)
                    allocationDeltas[directory] = allocationDeltas.GetValueOrDefault(directory) + delta;
            }
        }

        string path = previous.FullPath;
        updated = new ScanResult
        {
            Root = existing.Root, StartedUtc = existing.StartedUtc, Elapsed = existing.Elapsed + fresh.Elapsed,
            Volume = fresh.Volume ?? existing.Volume, Cancelled = existing.Cancelled, MemoryLimited = existing.MemoryLimited,
            IssueCount = existing.IssueCount - removedIssues + fresh.IssueCount,
            Issues = existing.Issues.Where(issue => !Paths.IsWithin(issue.Path, path)).Concat(fresh.Issues).Take(DiskScanner.StoredIssueLimit).ToArray(),
            LinkCount = existing.LinkCount - removedLinks + fresh.LinkCount, DuplicateLinkCount = duplicates,
            UnknownIdentityCount = existing.UnknownIdentityCount - removedUnknownIds + fresh.UnknownIdentityCount,
            NativeDirectoryCount = existing.NativeDirectoryCount + fresh.NativeDirectoryCount,
            FallbackDirectoryCount = existing.FallbackDirectoryCount + fresh.FallbackDirectoryCount,
            DiscoveryElapsed = existing.DiscoveryElapsed + fresh.DiscoveryElapsed,
            RefinementDirectoryCount = existing.RefinementDirectoryCount + fresh.RefinementDirectoryCount
        };
    }

    public ScanResult Commit()
    {
        parent.Children = siblings;
        for (var directory = parent; directory is not null; directory = directory.Parent)
        {
            directory.LogicalBytes += replacement.LogicalBytes - previous.LogicalBytes;
            directory.AllocatedBytes += replacement.AllocatedBytes - previous.AllocatedBytes;
            directory.FileCount += replacement.FileCount - previous.FileCount;
            directory.DirectoryCount += replacement.DirectoryCount - previous.DirectoryCount;
            directory.UnknownAllocationCount += replacement.UnknownAllocationCount - previous.UnknownAllocationCount;
            if (directory.HasDeletedDescendants)
                directory.HasDeletedDescendants = directory.Children.Any(node => node.IsDeleted || node.HasDeletedDescendants);
        }
        foreach (var (node, duplicate) in links)
        {
            node.AllocatedBytes = duplicate ? 0 : node.UnsharedAllocation;
            node.IsDuplicateLink = duplicate;
        }
        foreach (var (directory, delta) in allocationDeltas) directory.AllocatedBytes += delta;
        updated.HasDeletedItems = updated.Root.HasDeletedDescendants;
        return updated;
    }

    private static IEnumerable<DiskNode> WalkExcept(DiskNode root, DiskNode excluded)
    {
        var pending = new Stack<DiskNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (node == excluded) continue;
            yield return node;
            for (int i = node.Children.Length - 1; i >= 0; i--) pending.Push(node.Children[i]);
        }
    }
}
