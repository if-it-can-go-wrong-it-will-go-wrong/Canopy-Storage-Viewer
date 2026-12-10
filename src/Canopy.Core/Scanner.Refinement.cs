using System.ComponentModel;

namespace Canopy.Core;

public sealed partial class DiskScanner
{
    private readonly Queue<DiskNode> metadataQueue = new(), deferredMetadata = new();
    private readonly SemaphoreSlim metadataWake = new(0);
    private int metadataWorkers, activeMetadata;
    private long metadataDone, metadataTotal, metadataRevision, mutationRevision;
    private bool discoveryComplete;
    public long MetadataRevision => Interlocked.Read(ref metadataRevision);
    internal Action<DiskNode, CancellationToken>? BeforeRefinement { get; set; }
    private bool IsRefining { get { lock (scopeGate) return UsesRefinement && activeDirectoryReads == 0 && (discoveryComplete || activeMetadata > 0); } }

    // Called under scopeGate. Discovery always gets the storage first; a focused
    // folder is refined before the scanner waits for the rest of the drive.
    private void WakeMetadata()
    {
        if (metadataWorkers == 0 || (!discoveryComplete && (activeDirectoryReads > 0 || directoryQueue?.Reader.Count > 0))) return;
        int missing = metadataWorkers - metadataWake.CurrentCount;
        if (missing > 0) metadataWake.Release(missing);
    }
    private bool InsideMetadataScope(DiskNode directory)
    {
        if (focusedPath is null) return true;
        if (focusedDirectory is { } focus)
        { for (var node = directory; node is not null; node = node.Parent) if (node.Identity == focus.Identity) return true; return false; }
        return Paths.IsWithin(directory.FullPath, focusedPath);
    }
    private async Task RefineAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                await metadataWake.WaitAsync(token);
                while (true)
                {
                    DiskNode? directory = null;
                    lock (scopeGate)
                    {
                        if (!discoveryComplete && (activeDirectoryReads > 0 || directoryQueue?.Reader.Count > 0)) break;
                        while (metadataQueue.TryDequeue(out var next))
                        {
                            if (!InsideMetadataScope(next)) { deferredMetadata.Enqueue(next); continue; }
                            directory = next; activeMetadata++; break;
                        }
                        if (directory is null)
                        {
                            if (discoveryComplete && activeMetadata == 0 && deferredMetadata.Count == 0) return;
                            break;
                        }
                    }
                    try
                    {
                        using var background = BackgroundWork.Enter();
                        mutationReady.Wait(token);
                        if (!directory.IsDeleted) { BeforeRefinement?.Invoke(directory, token); ReadMetadata(directory, token); }
                    }
                    finally
                    {
                        Interlocked.Increment(ref metadataDone); Interlocked.Increment(ref metadataRevision);
                        lock (scopeGate) { activeMetadata--; WakeMetadata(); }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { memoryStop!.Cancel(); throw; }
    }
    private void RecordMetadataIssue(DiskNode node, string message)
    {
        node.Issue ??= message;
        Interlocked.Increment(ref node.ScanErrorCount);
        if (Interlocked.Increment(ref errors) <= StoredIssueLimit) issues.Enqueue(new(node.FullPath, message));
    }
    private void ReadMetadata(DiskNode directory, CancellationToken token)
    {
        long allocatedDelta = 0, resolved = 0;
        try
        {
            // A rename can race an already opened directory handle. Retry only the
            // unresolved records, never count a known file's hard-link ID twice.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                token.ThrowIfCancellationRequested(); mutationReady.Wait(token);
                if (directory.IsDeleted) return;
                string path = directory.FullPath;
                long version = Interlocked.Read(ref mutationRevision);
                var remaining = directory.Children.Where(n => !n.IsDeleted && (n.IsDirectory ? n.IdentityOnDisk == default : n.UnknownAllocationCount > 0))
                    .ToDictionary(n => n.Name, StringComparer.Ordinal);
                if (remaining.Count == 0) return;
                Volatile.Write(ref currentPath, path);
                void Add(NativeEntry entry)
                {
                    if (directory.IsDeleted) throw new OperationCanceledException();
                    if (!entry.AllocationKnown || !remaining.TryGetValue(entry.Name, out var node) || node.IsDeleted) return;
                    if (node.IsDirectory)
                    {
                        if (entry.Attributes.HasFlag(FileAttributes.Directory) && entry.CreatedUtc == node.CreatedUtc && entry.ModifiedUtc == node.ModifiedUtc)
                            node.IdentityOnDisk = entry.Id;
                        remaining.Remove(entry.Name);
                        return;
                    }
                    if (node.UnknownAllocationCount == 0) return;
                    if ((entry.Attributes & FileAttributes.Directory) != 0 || entry.Length != node.LogicalBytes || entry.ModifiedUtc != node.ModifiedUtc || entry.CreatedUtc != node.CreatedUtc)
                    { remaining.Remove(entry.Name); RecordMetadataIssue(node, "Файл змінився під час сканування; точний розмір на диску не підтверджено."); return; }
                    long allocation = entry.Allocated;
                    node.IdentityOnDisk = entry.Id;
                    if (!node.IsLink && entry.Id != default)
                    {
                        node.UnsharedAllocation = entry.Allocated;
                        Interlocked.Decrement(ref unknownIds);
                        if (!RememberIdentity(entry.Id))
                        { node.IsDuplicateLink = true; allocation = 0; Interlocked.Increment(ref duplicates); }
                    }
                    node.AllocatedBytes = allocation; node.UnknownAllocationCount = 0;
                    allocatedDelta += allocation; resolved++;
                    remaining.Remove(entry.Name);
                }
                try
                {
                    if (!NativeDirectory.Read(path, Add, token, directoryBufferBytes)) return;
                }
                catch (Exception e) when (attempt < 2 && e is IOException or Win32Exception && version != Interlocked.Read(ref mutationRevision))
                { continue; }
                if (version != Interlocked.Read(ref mutationRevision) && attempt < 2) continue;
                foreach (var node in remaining.Values)
                    if (!node.IsDirectory && !node.IsDeleted) RecordMetadataIssue(node, "Не вдалося підтвердити файл під час уточнення розміру на диску. Оновіть сканування.");
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || directory.IsDeleted) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException)
        { RecordMetadataIssue(directory, e.Message); }
        finally
        {
            for (var ancestor = directory; ancestor is not null; ancestor = ancestor.Parent)
            {
                Interlocked.Add(ref ancestor.AllocatedBytes, allocatedDelta);
                Interlocked.Add(ref ancestor.UnknownAllocationCount, -resolved);
            }
        }
    }
}
