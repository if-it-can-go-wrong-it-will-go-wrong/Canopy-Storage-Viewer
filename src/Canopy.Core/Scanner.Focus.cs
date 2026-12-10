using System.Threading.Channels;

namespace Canopy.Core;

public sealed partial class DiskScanner
{
    private readonly object scopeGate = new();
    private readonly Queue<DiskNode> deferredDirectories = new();
    private Channel<DiskNode>? directoryQueue;
    private DiskNode? focusedDirectory;
    private string? focusedPath;
    private int activeDirectoryReads;
    public bool HasFocusedScope { get { lock (scopeGate) return focusedPath is not null; } }
    public bool FocusedScopeFinished
    { get { lock (scopeGate) return focusedPath is not null && activeDirectoryReads == 0 && activeMetadata == 0 && metadataQueue.Count == 0 &&
        directoryQueue?.Reader.Count == 0 && (deferredDirectories.Count > 0 || deferredMetadata.Count > 0); } }

    // Defer other branches, preserving their queued work and all previously read nodes.
    public void FocusOnPath(string? path)
    {
        lock (scopeGate)
        {
            focusedPath = path is null ? null : Paths.Normalize(path);
            if (LiveRoot is { } root && focusedPath is not null && Paths.Equal(root.FullPath, focusedPath)) focusedPath = null;
            focusedDirectory = focusedPath is null || LiveRoot is null ? null : FindNode(LiveRoot, focusedPath);
            int count = deferredDirectories.Count;
            for (int i = 0; i < count; i++)
            {
                var directory = deferredDirectories.Dequeue();
                if (InsideScope(directory)) directoryQueue?.Writer.TryWrite(directory);
                else deferredDirectories.Enqueue(directory);
            }
            count = deferredMetadata.Count;
            for (int i = 0; i < count; i++)
            {
                var directory = deferredMetadata.Dequeue();
                if (InsideMetadataScope(directory)) metadataQueue.Enqueue(directory);
                else deferredMetadata.Enqueue(directory);
            }
            WakeMetadata();
        }
    }
    private bool InsideScope(DiskNode directory)
    {
        if (focusedPath is null) return true;
        if (focusedDirectory is { } focus)
        {
            for (var n = directory; n is not null; n = n.Parent) if (ReferenceEquals(n, focus)) return true;
            for (var n = focus; n is not null; n = n.Parent) if (ReferenceEquals(n, directory)) return true;
            return false;
        }
        string path = directory.FullPath;
        if (Paths.Equal(path, focusedPath)) focusedDirectory = directory;
        return Paths.IsWithin(path, focusedPath) || Paths.IsWithin(focusedPath, path);
    }
    private bool DeferOutsideFocus(DiskNode directory)
    {
        lock (scopeGate)
        {
            if (!InsideScope(directory)) { deferredDirectories.Enqueue(directory); WakeMetadata(); return true; }
            activeDirectoryReads++; return false;
        }
    }
    private void FinishFocusedRead() { lock (scopeGate) { activeDirectoryReads--; WakeMetadata(); } }
}
