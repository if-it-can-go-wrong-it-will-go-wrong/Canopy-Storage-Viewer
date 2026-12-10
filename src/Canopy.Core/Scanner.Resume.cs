namespace Canopy.Core;

public sealed partial class DiskScanner
{
    internal ScanResult? ResumeFrom { get; set; }
    internal Action<DiskNode, CancellationToken>? BeforeDirectoryRead { get; set; }
    internal bool DidResume { get; private set; }
    private TimeSpan elapsedBeforeResume;

    private void RestoreCheckpoint(DiskNode root, Action<DiskNode> enqueue, CancellationToken token)
    {
        var visited = new List<DiskNode>();
        foreach (var node in root.Walk())
        {
            token.ThrowIfCancellationRequested();
            metadataBytes += 288L + node.Name.Length * 2L;
            if (node.IsDirectory && !node.EnumerationFinished && !node.IsLink && !node.IsDeleted)
            {
                // A directory enumeration cursor cannot survive closing its handle.
                // Drop the incomplete entries before the iterator visits its children.
                node.Children = [];
                node.Issue = null;
                node.ScanErrorCount = 0;
                enqueue(node);
            }
            if (node.IsLink) links++;
            errors += node.ScanErrorCount;
            if (node.ScanErrorCount > 0 && node.Issue is { } issue && issues.Count < StoredIssueLimit)
                issues.Enqueue(new ScanIssue(node.FullPath, issue));
            if (!node.IsDirectory && !node.IsLink)
            {
                if (node.IdentityOnDisk == default) unknownIds++;
                else
                {
                    node.IsDuplicateLink = !RememberIdentity(node.IdentityOnDisk);
                    node.AllocatedBytes = node.IsDuplicateLink ? 0 : node.UnsharedAllocation;
                    if (node.IsDuplicateLink) duplicates++;
                }
            }
            visited.Add(node);
        }

        for (int i = visited.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var directory = visited[i];
            if (!directory.IsDirectory) continue;
            directory.FileCount = directory.DirectoryCount = directory.LogicalBytes = directory.AllocatedBytes = directory.UnknownAllocationCount = 0;
            directory.HasDeletedDescendants = false;
            bool needsMetadata = false;
            foreach (var child in directory.Children)
            {
                directory.FileCount += child.FileCount;
                directory.DirectoryCount += child.DirectoryCount + (child.IsDirectory ? 1 : 0);
                directory.LogicalBytes += child.LogicalBytes;
                directory.AllocatedBytes += child.AllocatedBytes;
                directory.UnknownAllocationCount += child.UnknownAllocationCount;
                directory.HasDeletedDescendants |= child.IsDeleted || child.HasDeletedDescendants;
                needsMetadata |= !child.IsDeleted && (child.IsDirectory ? child.IdentityOnDisk == default : child.UnknownAllocationCount > 0);
            }
            if (UsesRefinement && directory.EnumerationFinished && !directory.IsDeleted && needsMetadata)
            {
                metadataQueue.Enqueue(directory);
                metadataTotal++;
            }
        }
        files = root.FileCount;
        directories = root.DirectoryCount;
        bytes = root.LogicalBytes;
    }
}
