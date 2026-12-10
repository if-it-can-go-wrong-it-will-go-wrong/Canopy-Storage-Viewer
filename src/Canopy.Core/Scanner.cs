using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;

namespace Canopy.Core;

public sealed partial class DiskScanner
{
    private static readonly SemaphoreSlim networkReaders = new(2);
    private const int NetworkBatchPauseMs = 8;
    public DiskNode? LiveRoot { get; private set; }
    public bool FastDiscovery { get; init; } = true;
    private bool UsesRefinement => FastDiscovery && ActiveProfile?.IsNetwork != true;
    public TimeSpan DiscoveryElapsed { get; private set; }
    private long files, directories, bytes, errors, links, duplicates, native, fallback, unknownIds;
    private string currentPath = "";
    private readonly ConcurrentQueue<ScanIssue> issues = new();
    private readonly HashSet<FileIdentity>[] identities = Enumerable.Range(0, 32).Select(_ => new HashSet<FileIdentity>()).ToArray();
    private CancellationTokenSource? memoryStop;
    private long metadataBytes;
    private int memoryLimited;
    internal long MetadataBudgetBytes { get; set; } = MemoryPolicy.MetadataBudget(MemoryPolicy.AvailableBytes);
    public const int StoredIssueLimit = 2000;
    public ScanIssue[] ReadIssues() => issues.ToArray();
    private bool RememberIdentity(FileIdentity id)
    {
        var bucket = identities[(uint)id.GetHashCode() % (uint)identities.Length];
        lock (bucket) return bucket.Add(id);
    }
    private readonly Stopwatch watch = new();
    private long previewRevision;
    private int directoryBufferBytes = 65536;
    public ScanProfile? ActiveProfile { get; private set; }
    public long PreviewRevision => Interlocked.Read(ref previewRevision);
    public ScanProgress Progress => new(Interlocked.Read(ref files), Interlocked.Read(ref directories), Interlocked.Read(ref bytes),
        Interlocked.Read(ref errors), Volatile.Read(ref currentPath), elapsedBeforeResume + watch.Elapsed)
    { Refining = IsRefining, RefinedDirectories = Interlocked.Read(ref metadataDone), RefinementDirectories = Interlocked.Read(ref metadataTotal) };

    public async Task<ScanResult> ScanAsync(string path, int workers, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var budgetStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        memoryStop = budgetStop; token = budgetStop.Token;
        path = Paths.Normalize(path);
        var started = DateTime.UtcNow;
        watch.Start();
        var attributes = FileAttributes.Directory;
        var modified = DateTime.MinValue; var created = DateTime.MinValue;
        try
        {
            using var io = new NativeIoCancellation(token);
            var info = new DirectoryInfo(path);
            attributes = info.Attributes; modified = info.LastWriteTimeUtc; created = info.CreationTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Native enumeration records the actual error below. */ }
        using (var io = new NativeIoCancellation(token)) ActiveProfile = Volumes.Profile(path);
        token.ThrowIfCancellationRequested();
        var saved = ResumeFrom;
        ResumeFrom = null;
        bool resume = saved is not null && saved.Root.EnumerationFinished && Paths.Equal(saved.Root.Name, path) &&
            attributes.HasFlag(FileAttributes.Directory) && attributes != (FileAttributes)(-1) && created == saved.Root.CreatedUtc;
        var root = resume ? saved!.Root : new DiskNode { Name = path, IsDirectory = true, Attributes = attributes, ModifiedUtc = modified, CreatedUtc = created };
        SystemFiles.Initialize(root);
        var channel = Channel.CreateUnbounded<DiskNode>(new UnboundedChannelOptions { AllowSynchronousContinuations = false });
        lock (scopeGate) directoryQueue = channel;
        long outstanding = 0;
        void Enqueue(DiskNode directory)
        {
            Interlocked.Increment(ref outstanding);
            channel.Writer.TryWrite(directory);
        }
        if (resume)
        {
            started = saved!.StartedUtc;
            elapsedBeforeResume = saved.Elapsed;
            RestoreCheckpoint(root, Enqueue, token);
            DidResume = true;
            Interlocked.Increment(ref previewRevision);
        }
        else Enqueue(root);
        LiveRoot = root;
        if (outstanding == 0) channel.Writer.TryComplete();
        directoryBufferBytes = ActiveProfile.BufferBytes;
        if (workers == 0) workers = ActiveProfile.Workers;
        bool network = ActiveProfile.IsNetwork;
        workers = Math.Clamp(workers, 1, network ? 2 : 16);
        ActiveProfile = ActiveProfile with { Workers = workers };
        metadataWorkers = UsesRefinement ? Math.Min(workers, 8) : 0;
        var refiners = Enumerable.Range(0, metadataWorkers).Select(_ => Task.Run(() => RefineAsync(token))).ToArray();
        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (await channel.Reader.WaitToReadAsync(token))
                {
                    // Batch short directory jobs under one background-priority scope.
                    // Dispose it before awaiting, so thread-pool priorities are always restored.
                    using var background = BackgroundWork.Enter();
                    for (int batch = 0; batch < 32 && channel.Reader.TryRead(out var dir); batch++)
                    {
                        token.ThrowIfCancellationRequested();
                        mutationReady.Wait(token);
                        if (DeferOutsideFocus(dir)) continue;
                        try
                        {
                            if (dir.IsDeleted) continue;
                            if (network) networkReaders.Wait(token);
                            try { ReadDirectory(dir, token, network); }
                            finally { if (network) networkReaders.Release(); }
                            if (!token.IsCancellationRequested && !dir.IsDeleted)
                            {
                                foreach (var child in dir.Children)
                                    if (child.IsDirectory && !child.IsLink && !child.IsDeleted)
                                        Enqueue(child);
                            }
                        }
                        finally
                        {
                            FinishFocusedRead();
                            if (Interlocked.Decrement(ref outstanding) == 0) { DiscoveryElapsed = watch.Elapsed; channel.Writer.TryComplete(); }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) { channel.Writer.TryComplete(e); budgetStop.Cancel(); throw; }
        }, CancellationToken.None)).ToArray();
        try
        {
            await Task.WhenAll(tasks);
            lock (scopeGate) { discoveryComplete = true; if (DiscoveryElapsed == default) DiscoveryElapsed = watch.Elapsed; WakeMetadata(); }
            await Task.WhenAll(refiners);
        }
        catch
        {
            budgetStop.Cancel();
            try { await Task.WhenAll(refiners); } catch (OperationCanceledException) { }
            throw;
        }
        finally
        {
            foreach (var bucket in identities) { bucket.Clear(); bucket.TrimExcess(); }
            lock (scopeGate) { directoryQueue = null; deferredDirectories.Clear(); metadataQueue.Clear(); deferredMetadata.Clear(); }
        }
        watch.Stop();
        // A disconnected share must not delay a finished/cancelled result indefinitely.
        VolumeInfo? volume = null;
        if (!token.IsCancellationRequested)
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
            probe.CancelAfter(1200);
            var probeToken = probe.Token;
            var volumeTask = Task.Run(() => { using var io = new NativeIoCancellation(probeToken); return Volumes.Read(path, probeToken); }, probeToken);
            try { volume = await volumeTask.WaitAsync(probeToken); }
            catch (OperationCanceledException) when (probeToken.IsCancellationRequested) { }
        }
        return new ScanResult { Root = root, StartedUtc = started, Elapsed = elapsedBeforeResume + watch.Elapsed, Cancelled = token.IsCancellationRequested, HasDeletedItems = root.HasDeletedDescendants,
            Volume = volume, IssueCount = errors, Issues = issues.ToArray(), LinkCount = links, DuplicateLinkCount = duplicates, MemoryLimited = memoryLimited != 0,
            NativeDirectoryCount = native, FallbackDirectoryCount = fallback, UnknownIdentityCount = unknownIds,
            DiscoveryElapsed = DiscoveryElapsed, RefinementDirectoryCount = metadataDone };
    }

    private void ReadDirectory(DiskNode dir, CancellationToken token, bool network)
    {
        var path = dir.FullPath;
        Volatile.Write(ref currentPath, path);
        BeforeDirectoryRead?.Invoke(dir, token);
        var children = new List<DiskNode>();
        long lastPublish = Stopwatch.GetTimestamp();
        int lastPublishedCount = 0;
        long localLogical = 0, localAllocated = 0, localUnknown = 0, localFiles = 0, localDirs = 0;
        void Add(NativeEntry entry)
        {
            if (dir.IsDeleted) throw new OperationCanceledException();
            // Conservative estimate includes names, child arrays, ID sets and preview references.
            // Stop with an explicit partial result instead of exhausting a small computer's RAM.
            if (Interlocked.Add(ref metadataBytes, 288L + entry.Name.Length * 2L) > MetadataBudgetBytes)
            {
                if (Interlocked.Exchange(ref memoryLimited, 1) == 0)
                {
                    const string message = "Досягнуто безпечного бюджету пам’яті. Показано частковий результат; відкрийте меншу папку й натисніть «Сканувати».";
                    var root = LiveRoot!;
                    root.Issue = message;
                    Interlocked.Increment(ref root.ScanErrorCount);
                    if (Interlocked.Increment(ref errors) <= StoredIssueLimit) issues.Enqueue(new ScanIssue(path, message));
                }
                memoryStop!.Cancel(); token.ThrowIfCancellationRequested();
            }
            bool isDir = (entry.Attributes & FileAttributes.Directory) != 0;
            bool isReparse = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
            bool isLink = isReparse && (entry.ReparseTag == 0 || (entry.ReparseTag & 0x20000000) != 0);
            var node = new DiskNode { Name = entry.Name, Parent = dir, IsDirectory = isDir, Attributes = entry.Attributes,
                ModifiedUtc = entry.ModifiedUtc, CreatedUtc = entry.CreatedUtc, IsLink = isLink,
                LogicalBytes = isDir ? 0 : entry.Length, AllocatedBytes = isDir ? 0 : entry.Allocated,
                FileCount = isDir ? 0 : 1, UnknownAllocationCount = !isDir && !entry.AllocationKnown ? 1 : 0,
                EnumerationFinished = !isDir || isLink };
            SystemFiles.Initialize(node);
            if (isLink) { Interlocked.Increment(ref links); node.Issue = "Посилання: ціль не сканувалася, щоб уникнути повторів і циклів."; }
            if (isDir)
            {
                localDirs++;
                Interlocked.Increment(ref directories);
            }
            else
            {
                if (!isLink && entry.Id == default) Interlocked.Increment(ref unknownIds);
                if (entry.AllocationKnown && !isLink && entry.Id != default)
                {
                    node.IdentityOnDisk = entry.Id;
                    node.UnsharedAllocation = entry.Allocated;
                    if (!RememberIdentity(entry.Id))
                    {
                        node.IsDuplicateLink = true;
                        node.AllocatedBytes = 0;
                        Interlocked.Increment(ref duplicates);
                    }
                }
                localFiles++;
                localLogical += node.LogicalBytes;
                localAllocated += node.AllocatedBytes;
                localUnknown += node.UnknownAllocationCount;
                Interlocked.Increment(ref files);
                Interlocked.Add(ref bytes, node.LogicalBytes);
            }
            children.Add(node);
            // Large/slow directories become visible in batches without copying on every entry.
            if ((children.Count & 255) == 0 && children.Count - lastPublishedCount >= Math.Max(256, lastPublishedCount / 8) &&
                Stopwatch.GetElapsedTime(lastPublish).TotalMilliseconds >= (network ? 240 : 180))
            {
                Volatile.Write(ref dir.Children, children.ToArray());
                lastPublishedCount = children.Count;
                Interlocked.Increment(ref previewRevision); lastPublish = Stopwatch.GetTimestamp();
            }
        }
        bool ReadNative()
        {
            if (!network) return (UsesRefinement && NativeDirectory.ReadFast(path, Add, token)) ||
                NativeDirectory.Read(path, Add, token, directoryBufferBytes);
            try
            {
                if (NativeDirectory.Read(path, Add, token, directoryBufferBytes, NetworkBatchPauseMs) && children.Count > 0) return true;
            }
            catch (Win32Exception e) when (children.Count == 0 && e.NativeErrorCode is 1 or 5 or 50 or 87 or 120)
            { /* Some shares allow name enumeration but not the richer query. */ }
            // Some shares report end-of-directory for the richer query even when names exist.
            return NativeDirectory.ReadFast(path, Add, token, NetworkBatchPauseMs);
        }
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (ReadNative()) Interlocked.Increment(ref native);
                    else { Interlocked.Increment(ref fallback); NativeDirectory.ReadFallback(path, Add, token, network ? NetworkBatchPauseMs : 0); }
                    break;
                }
                catch (Exception e) when (attempt == 0 && children.Count == 0 && e is IOException or Win32Exception)
                {
                    // A directory may have been renamed between the queue check and opening it.
                    mutationReady.Wait(token);
                    if (dir.IsDeleted) throw new OperationCanceledException();
                    string updated = dir.FullPath;
                    if (Paths.Equal(path, updated)) throw;
                    path = updated; Volatile.Write(ref currentPath, path);
                }
            }
            dir.EnumerationFinished = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || dir.IsDeleted)
        { if (!dir.IsDeleted && dir.Issue is null) dir.Issue = "Сканування зупинено."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException)
        {
            dir.Issue = e.Message;
            Interlocked.Increment(ref dir.ScanErrorCount);
            if (Interlocked.Increment(ref errors) <= StoredIssueLimit) issues.Enqueue(new ScanIssue(path, e.Message));
        }
        finally
        {
            if (dir.IsDeleted)
                foreach (var child in children) MarkDeleted(child);
            Volatile.Write(ref dir.Children, children.ToArray());
            Interlocked.Increment(ref previewRevision);
            for (var ancestor = dir; ancestor is not null; ancestor = ancestor.Parent)
            {
                Interlocked.Add(ref ancestor.LogicalBytes, localLogical);
                Interlocked.Add(ref ancestor.AllocatedBytes, localAllocated);
                Interlocked.Add(ref ancestor.FileCount, localFiles);
                Interlocked.Add(ref ancestor.DirectoryCount, localDirs);
                Interlocked.Add(ref ancestor.UnknownAllocationCount, localUnknown);
            }
            if (UsesRefinement && !dir.IsDeleted && localUnknown > 0 && !token.IsCancellationRequested)
                lock (scopeGate) { metadataQueue.Enqueue(dir); metadataTotal++; }
        }
    }

}
