namespace Canopy.Core;

public sealed partial class DiskScanner
{
    private sealed class PreviewFolder(DiskNode source, DiskNode copy)
    {
        public readonly DiskNode Source = source, Copy = copy;
        public DiskNode[] Captured = [];
    }
    private readonly List<PreviewFolder> previewFolders = [];
    private readonly object previewGate = new();
    private DiskNode? previewRoot;

    // The caller finishes preparing one frame before requesting the next. Previously copied
    // file records are reused; only newly published directory entries are appended.
    // The scanner never waits on this gate or on the renderer.
    public DiskNode? Preview(CancellationToken token = default)
    {
        lock (previewGate)
        {
            token.ThrowIfCancellationRequested();
            var source = LiveRoot;
            if (source is null) return null;
            static DiskNode Copy(DiskNode n, DiskNode? parent) => new()
            {
                Source = n,
                Name = n.Name, Parent = parent, IsDirectory = n.IsDirectory, Attributes = n.Attributes,
                ModifiedUtc = n.ModifiedUtc, CreatedUtc = n.CreatedUtc, IsLink = n.IsLink,
                IsDuplicateLink = n.IsDuplicateLink, EnumerationFinished = n.EnumerationFinished, Issue = n.Issue,
                IsDeleted = n.IsDeleted || parent?.IsDeleted == true, HasDeletedDescendants = n.HasDeletedDescendants,
                IsSystemLocation = n.IsSystemLocation,
                IsRecycleBin = n.IsRecycleBin,
                LogicalBytes = n.IsDirectory ? 0 : n.LogicalBytes, AllocatedBytes = n.IsDirectory ? 0 : n.AllocatedBytes,
                FileCount = n.IsDirectory ? 0 : 1, UnknownAllocationCount = n.IsDirectory ? 0 : n.UnknownAllocationCount
            };
            if (previewRoot is null)
            {
                previewRoot = Copy(source, null);
                previewFolders.Add(new PreviewFolder(source, previewRoot));
            }
            for (int i = 0; i < previewFolders.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var folder = previewFolders[i];
                var published = Volatile.Read(ref folder.Source.Children);
                folder.Copy.EnumerationFinished = folder.Source.EnumerationFinished; folder.Copy.Issue = folder.Source.Issue;
                folder.Copy.Name = folder.Source.Name; folder.Copy.IsDeleted = folder.Source.IsDeleted || folder.Copy.Parent?.IsDeleted == true;
                folder.Copy.HasDeletedDescendants = folder.Source.HasDeletedDescendants;
                folder.Copy.AllocatedBytes = Interlocked.Read(ref folder.Source.AllocatedBytes);
                folder.Copy.UnknownAllocationCount = Interlocked.Read(ref folder.Source.UnknownAllocationCount);
                if (ReferenceEquals(published, folder.Captured)) continue;
                var prior = folder.Copy.Children;
                if (published.Length == prior.Length) { folder.Captured = published; continue; }
                var children = new DiskNode[published.Length];
                Array.Copy(prior, children, prior.Length);
                List<PreviewFolder>? addedFolders = null;
                long logical = 0, files = 0, dirs = 0;
                for (int j = prior.Length; j < published.Length; j++)
                {
                    if ((j & 255) == 0) token.ThrowIfCancellationRequested();
                    var node = published[j].IsDirectory ? Copy(published[j], folder.Copy) : published[j]; children[j] = node;
                    if (node.IsDirectory) { dirs++; (addedFolders ??= []).Add(new PreviewFolder(published[j], node)); }
                    else { files++; logical += node.LogicalBytes; RememberPreviewFile(node); }
                }
                folder.Copy.Children = children; folder.Captured = published;
                if (addedFolders is not null) previewFolders.AddRange(addedFolders);
                for (var ancestor = folder.Copy; ancestor is not null; ancestor = ancestor.Parent)
                {
                    ancestor.LogicalBytes += logical; ancestor.FileCount += files; ancestor.DirectoryCount += dirs;
                }
            }
            return previewRoot;
        }
    }
    public void ReleasePreview()
    {
        lock (previewGate) { previewFolders.Clear(); previewRoot = null; previewLargest.Clear(); largestScope = null; }
    }

    private DiskNode? largestScope;
    private readonly PriorityQueue<DiskNode, long> previewLargest = new();
    private void RememberPreviewFile(DiskNode node)
    {
        if (largestScope is null) return;
        if (largestScope.Identity != LiveRoot?.Identity)
        {
            var ancestor = node.Parent;
            while (ancestor is not null && ancestor.Identity != largestScope.Identity) ancestor = ancestor.Parent;
            if (ancestor is null) return;
        }
        previewLargest.Enqueue(node, node.LogicalBytes);
        if (previewLargest.Count > Statistics.LargestFileLimit) previewLargest.Dequeue();
    }
    public List<DiskNode> LargestInPreview(DiskNode directory, CancellationToken token = default)
    {
        lock (previewGate)
        {
            if (largestScope?.Identity != directory.Identity)
            {
                largestScope = directory; previewLargest.Clear();
                foreach (var node in directory.Walk())
                { token.ThrowIfCancellationRequested(); if (!node.IsDirectory) RememberPreviewFile(node); }
            }
            return previewLargest.UnorderedItems.Select(x => x.Element).OrderByDescending(n => n.LogicalBytes).ToList();
        }
    }
}
