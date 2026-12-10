using System.ComponentModel;
using Canopy.Core;

internal static partial class Program
{
    private static async Task CheckMutationTargetsAsync(string workspace)
    {
        string root = Path.Combine(workspace, "mutation-targets");
        string path = Path.Combine(root, "%TEMP%.bin"), folder = Path.Combine(root, "folder");
        Directory.CreateDirectory(folder);
        File.WriteAllText(path, "first");
        var scan = await new DiskScanner().ScanAsync(root, 1, default);
        var node = scan.Root.Children.Single(n => !n.IsDirectory);
        var dir = scan.Root.Children.Single(n => n.IsDirectory);
        var target = MutationTarget.Capture(node, scan);
        target.Revalidate();
        Paths.ValidateMutation(dir, scan);
        Check(target.FullPath == path, "unchanged file and folder pass, including a literal environment variable in a filename");

        static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (IOException ex) when (ex.Message == MutationStamp.Changed().Message) { return true; }
        }
        var originalId = node.IdentityOnDisk;
        Check(originalId != default && dir.IdentityOnDisk != default, "refined NTFS scan retains identities for file and folder");
        node.IdentityOnDisk = default;
        var earlyTarget = MutationTarget.Capture(node, scan);
        File.Move(path, path + ".original");
        File.WriteAllBytes(path, new byte[128]);
        Check(Refused(() => Paths.ValidateMutation(node, scan)), "fallback metadata refuses a different-sized replacement before confirmation");
        File.WriteAllText(path, "other");
        File.SetCreationTimeUtc(path, node.CreatedUtc);
        File.SetLastWriteTimeUtc(path, node.ModifiedUtc);
        Check(Refused(earlyTarget.Revalidate), "a preview without a scan ID still detects an identical-metadata replacement after confirmation");
        node.IdentityOnDisk = originalId;
        Check(Refused(() => Paths.ValidateMutation(node, scan)), "scan identity rejects a different NTFS file with the same name, length and timestamps");
        Check(Refused(target.Revalidate), "recycle preflight refuses a replacement present after confirmation");
        Check(Refused(() => target.Rename("unwanted.bin")) && File.ReadAllText(path) == "other" &&
            !File.Exists(Path.Combine(root, "unwanted.bin")), "rename refuses a replacement and preserves its data and name");

        var dirTarget = MutationTarget.Capture(dir, scan);
        Directory.Move(folder, folder + ".original");
        Directory.CreateDirectory(folder);
        Directory.SetCreationTimeUtc(folder, dir.CreatedUtc);
        Directory.SetLastWriteTimeUtc(folder, dir.ModifiedUtc);
        Check(Refused(dirTarget.Revalidate) && Refused(() => Paths.ValidateMutation(dir, scan)),
            "a replacement directory with identical timestamps is refused before and after confirmation");

        File.Move(path, path + ".replacement");
        Directory.CreateDirectory(path);
        node.IdentityOnDisk = default;
        Check(Refused(() => Paths.ValidateMutation(node, scan)), "metadata fallback rejects file-to-folder replacement");
        var fresh = await new DiskScanner { FastDiscovery = false }.ScanAsync(root, 1, default);
        var replacement = fresh.Root.Children.Single(n => n.Name.EndsWith(".replacement"));
        var rename = MutationTarget.Capture(replacement, fresh);
        string kept = Path.Combine(root, "kept.bin");
        File.WriteAllText(kept, "existing");
        bool collision = false;
        try { rename.Rename("kept.bin"); } catch (Win32Exception) { collision = true; }
        Check(collision && File.ReadAllText(kept) == "existing" && File.Exists(replacement.FullPath),
            "handle rename preserves both files when the destination already exists");
        rename.Rename("перейменовано.bin");
        Check(File.ReadAllText(Path.Combine(root, "перейменовано.bin")) == "other" && !File.Exists(replacement.FullPath),
            "confirmed handle renames the selected file to a Unicode name");
        string folderOnly = Path.Combine(workspace, "directory-only");
        Directory.CreateDirectory(Path.Combine(folderOnly, "child"));
        var onlyDirs = await new DiskScanner().ScanAsync(folderOnly, 1, default);
        Check(onlyDirs.Root.Children.Single().IdentityOnDisk != default && onlyDirs.IssueCount == 0,
            "a fast scan records the identity of a directory even when it has no file siblings");
        var freshDir = fresh.Root.Children.Single(n => n.Name == "folder");
        MutationTarget.Capture(freshDir, fresh).Rename("renamed-folder");
        Check(Directory.Exists(Path.Combine(root, "renamed-folder")) && !Directory.Exists(folder), "confirmed handle renames a directory");
    }

    private static void CheckFilterPaths()
    {
        DiskNode Folder(DiskNode? parent, string name, bool hidden = false)
        {
            var node = new DiskNode { Name = name, Parent = parent, IsDirectory = true,
                Attributes = FileAttributes.Directory | (hidden ? FileAttributes.Hidden | FileAttributes.System : 0) };
            if (parent is not null) parent.Children = [.. parent.Children, node];
            return node;
        }
        DiskNode Leaf(DiskNode parent, string filename, int size, bool hidden = false)
        {
            var node = new DiskNode { Name = filename, Parent = parent, LogicalBytes = size, FileCount = 1,
                Attributes = hidden ? FileAttributes.Hidden : FileAttributes.Normal };
            parent.Children = [.. parent.Children, node];
            return node;
        }
        var root = Folder(null, @"C:\", hidden: true);
        var project = Folder(root, "Project");
        var cached = Leaf(Folder(Folder(project, "Cache"), "inner"), "a.bin", 2);
        var adjacent = Leaf(Folder(project, "Cache2"), "b.bin", 4);
        var other = Leaf(Folder(Folder(root, "Other"), "Cache"), "c.bin", 8);
        var hiddenFile = Leaf(root, "private.txt", 16, hidden: true);
        var hiddenFolderFile = Leaf(Folder(root, "private", hidden: true), "public-name.txt", 32);
        ViewIndex Build(FilterSpec f) => ViewIndex.Build(root, SizeMetric.Logical, f, default);
        var visible = Build(new() { HideHidden = true });
        Check(visible.Matches(root) == 3 && visible.Weight(root) == 14 && !visible.Visible(hiddenFile) && !visible.Visible(hiddenFolderFile),
            "hidden system volume root retains visible children while hidden descendants remain excluded");
        foreach (var mask in new[] { @"Project\Cache", @"\project\CACHE", "PROJECT/Cache", @"Projec?\Cache" })
        {
            var index = Build(new() { HideHidden = true, Exclude = mask });
            Check(index.Matches(root) == 2 && index.Weight(root) == 12 && !index.Visible(cached) && index.Visible(adjacent) && index.Visible(other),
                "relative folder mask prunes exactly its matched subtree: " + mask);
        }
        Check(Build(new() { HideHidden = true, Exclude = "Cache" }).Weight(root) == 4, "bare folder exclusion still applies in multiple branches");
        Check(Build(new() { Include = @"Other\Cache\*.bin" }).Weight(root) == 8 &&
            Build(new() { HideHidden = true, Exclude = "Other/Cache/c.bin" }).Weight(root) == 6,
            "file include and exclude use the same path rules as directories");
    }

    private static async Task CheckDriveProbesAsync()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int slowCalls = 0, quickCalls = 0;
        var quick = new VolumeInfo(@"C:\", "Local", "NTFS", "SSD", 100, 50, 50);
        var recovered = quick with { Path = @"R:\", Label = "Network" };
        var pool = new DriveProbes((path, token) =>
        {
            if (Paths.Equal(path, quick.Path)) { Interlocked.Increment(ref quickCalls); return quick; }
            if (Interlocked.Increment(ref slowCalls) == 1)
            {
                entered.SetResult();
                release.Wait(TimeSpan.FromSeconds(15)); // This provider ignores cancellation.
                token.ThrowIfCancellationRequested();
            }
            return recovered;
        }, TimeSpan.FromSeconds(1));
        try
        {
            var first = pool.ReadAsync(@"R:\");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var burst = Enumerable.Range(0, 100).AsParallel().Select(_ => pool.ReadAsync(@"r:\")).ToArray();
            Check(burst.All(t => ReferenceEquals(t, first)) && slowCalls == 1, "concurrent refreshes share one physical network request");
            Check(await pool.ReadAsync(quick.Path) == quick && quickCalls == 1, "a stalled drive does not block a healthy drive");
            Check(await first.WaitAsync(TimeSpan.FromSeconds(4)) is null, "an unresponsive drive returns promptly at its UI deadline");
            Check(Enumerable.Range(0, 100).All(_ => ReferenceEquals(pool.ReadAsync(@"R:\"), first)) && slowCalls == 1,
                "refresh after timeout does not queue more work while the original provider call is stuck");
            release.Set();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Task<VolumeInfo?> retry;
            do { await Task.Delay(10, timeout.Token); retry = pool.ReadAsync(@"R:\"); } while (ReferenceEquals(retry, first));
            Check(await retry == recovered && slowCalls == 2, "one fresh read succeeds after a timed-out provider releases its slot");
        }
        finally { release.Set(); }
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelPool = new DriveProbes((_, token) =>
        {
            started.SetResult();
            if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) stopped.SetResult();
            return null;
        }, TimeSpan.FromSeconds(15));
        using var firstReader = new CancellationTokenSource();
        using var secondReader = new CancellationTokenSource();
        var one = cancelPool.ReadAsync(quick.Path, firstReader.Token);
        var two = cancelPool.ReadAsync(quick.Path, secondReader.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        firstReader.Cancel();
        try { await one; } catch (OperationCanceledException) { }
        Check(one.IsCanceled && !two.IsCompleted, "stopping one scan leaves the shared probe available to its other reader");
        secondReader.Cancel();
        try { await two; } catch (OperationCanceledException) { }
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(two.IsCanceled, "stopping the last reader cancels native I/O before the drive deadline");
        int attempts = 0;
        var failed = new DriveProbes((_, _) => ++attempts == 1 ? throw new IOException("test failure") : quick, TimeSpan.FromSeconds(3));
        bool reported = false;
        try { await failed.ReadAsync(quick.Path); } catch (IOException) { reported = true; }
        Check(reported && await failed.ReadAsync(quick.Path) == quick && attempts == 2, "failed probes release the slot and can be retried");
    }
}
