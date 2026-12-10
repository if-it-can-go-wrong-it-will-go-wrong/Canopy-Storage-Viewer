using Canopy.Core;

internal static partial class Program
{
    private static async Task CheckScanResumeAsync(string workspace)
    {
        string directory = Path.Combine(workspace, "resume-" + Guid.NewGuid().ToString("N"));
        string first = Path.Combine(directory, "A");
        string second = Path.Combine(directory, "B");
        string later = Path.Combine(directory, "C");
        WriteFile(Path.Combine(directory, "original.bin"), 8193);
        foreach (var branch in new[] { first, second, later })
        {
            WriteFile(Path.Combine(branch, "file.bin"), 3000);
            Check(CreateHardLinkW(Path.Combine(branch, "linked.bin"), Path.Combine(directory, "original.bin"), IntPtr.Zero),
                "create hard link across unfinished scan branches");
        }

        using var cancel = new CancellationTokenSource();
        using var paused = new ManualResetEventSlim();
        int startedBranches = 0;
        var scanner = new DiskScanner
        {
            FastDiscovery = false,
            BeforeDirectoryRead = (node, token) =>
            {
                if (node.Parent is null || ++startedBranches != 2) return;
                paused.Set();
                token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
            }
        };
        var interrupted = Task.Run(() => scanner.ScanAsync(directory, 1, cancel.Token));
        try { Check(await Task.Run(() => paused.Wait(TimeSpan.FromSeconds(8))), "interrupted scan reaches a pending directory"); }
        finally { cancel.Cancel(); }
        var partial = await interrupted.WaitAsync(TimeSpan.FromSeconds(8));
        Check(partial.Cancelled && partial.Root.EnumerationFinished && partial.Root.Children.Count(n => n.IsDirectory && n.EnumerationFinished) == 1,
            "interruption preserves completed and pending directories separately");

        var completed = partial.Root.Children.Single(n => n.IsDirectory && n.EnumerationFinished);
        var partialBranch = partial.Root.Children.First(n => n.IsDirectory && !n.EnumerationFinished);
        // Simulate the published prefix of an interrupted enumeration. A stale
        // file here must disappear, along with its totals, when this dir is retried.
        partialBranch.Children = [new DiskNode { Name = "old-prefix.bin", Parent = partialBranch, LogicalBytes = 777,
            AllocatedBytes = 4096, FileCount = 1 }];
        partialBranch.FileCount = 1; partial.Root.FileCount++;
        partialBranch.LogicalBytes = 777; partial.Root.LogicalBytes += 777;
        partialBranch.AllocatedBytes = 4096; partial.Root.AllocatedBytes += 4096;

        string cache = Path.Combine(workspace, "resume-state-" + Guid.NewGuid().ToString("N"));
        Check(Snapshot.SaveCheckpoint(partial, cache, default), "interrupted scan can be saved atomically");
        var state = Snapshot.LoadCheckpoint(cache, default);
        var reads = new List<string>();
        var restart = new DiskScanner { FastDiscovery = false, ResumeFrom = state, BeforeDirectoryRead = (node, _) => reads.Add(node.FullPath) };
        var resumed = await restart.ScanAsync(directory, 1, default).WaitAsync(TimeSpan.FromSeconds(8));
        var clean = await new DiskScanner { FastDiscovery = false }.ScanAsync(directory, 1, default);
        Check(restart.DidResume && reads.Count == 2 && !reads.Any(path => Paths.Equal(path, directory) || Paths.Equal(path, completed.FullPath)) &&
            reads.Any(path => Paths.Equal(path, partialBranch.FullPath)), "resume only opens directories left unfinished");
        Check(!resumed.Cancelled && resumed.Root.FileCount == clean.Root.FileCount && resumed.Root.LogicalBytes == clean.Root.LogicalBytes &&
            resumed.Root.AllocatedBytes == clean.Root.AllocatedBytes && resumed.DuplicateLinkCount == clean.DuplicateLinkCount &&
            resumed.Root.Walk().All(n => n.Name != "old-prefix.bin"), "resume preserves exact totals and deduplicates hard links across the saved and new parts");
        try { Snapshot.Load(cache); throw new InvalidOperationException("Checkpoint opened as an exported snapshot."); }
        catch (InvalidDataException) { Check(true, "internal scan checkpoints stay separate from exported snapshots"); }
    }
}
