using Canopy.Core;

internal static partial class Program
{
    private static async Task CheckFastScanAsync(string fixture, string workspace)
    {
        var accurate = await new DiskScanner { FastDiscovery = false }.ScanAsync(fixture, 4, default);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var scanner = new DiskScanner { BeforeRefinement = (_, token) => { entered.Set(); release.Wait(token); } };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pending = scanner.ScanAsync(fixture, 4, timeout.Token);
        Check(await Task.Run(() => entered.Wait(5000)), "fast discovery reaches the separate allocation-refinement stage");
        try
        {
            Check(!pending.IsCompleted && scanner.LiveRoot!.FileCount == accurate.Root.FileCount && scanner.LiveRoot.LogicalBytes == accurate.Root.LogicalBytes &&
                scanner.LiveRoot.UnknownAllocationCount == scanner.LiveRoot.FileCount && scanner.LiveRoot.AllocatedBytes == 0,
                "complete logical map is available before allocation, with unknown sizes rather than invented values");
            var preview = scanner.Preview()!;
            var largest = scanner.LargestInPreview(preview);
            var expected = Statistics.Largest(preview, ViewIndex.Build(preview, SizeMetric.Logical, new(), default), default);
            Check(largest.Select(n => n.LogicalBytes).SequenceEqual(expected.Select(n => n.LogicalBytes)), "incremental live top-100 agrees with full statistics");
            long geometry = scanner.PreviewRevision;
            release.Set(); var fast = await pending;
            Check(fast.Root.LogicalBytes == accurate.Root.LogicalBytes && fast.Root.AllocatedBytes == accurate.Root.AllocatedBytes &&
                fast.Root.UnknownAllocationCount == accurate.Root.UnknownAllocationCount && fast.DuplicateLinkCount == accurate.DuplicateLinkCount &&
                fast.UnknownIdentityCount == accurate.UnknownIdentityCount && fast.IssueCount == accurate.IssueCount,
                "refined fast scan matches accurate scanning for allocation, hard links, sparse files and errors");
            string Key(DiskNode n) => $"{n.FullPath}|{n.IsDirectory}|{n.IsLink}|{n.LogicalBytes}";
            Check(fast.Root.Walk().Select(Key).Order().SequenceEqual(accurate.Root.Walk().Select(Key).Order()),
                "fast discovery preserves names, hierarchy, link handling and logical sizes");
            Check(scanner.PreviewRevision == geometry && scanner.MetadataRevision > 0 && scanner.Preview()!.AllocatedBytes == fast.Root.AllocatedBytes,
                "refinement updates preview metadata without invalidating map geometry");
            Check(fast.DiscoveryElapsed > TimeSpan.Zero && fast.DiscoveryElapsed < fast.Elapsed && fast.RefinementDirectoryCount > 0,
                "scan timing separates discovery from complete accurate results");
            string snapshot = Path.Combine(workspace, "two-stage.canopy");
            Snapshot.Save(fast, snapshot); var restored = Snapshot.Load(snapshot);
            Check(Math.Abs((restored.DiscoveryElapsed - fast.DiscoveryElapsed).TotalMilliseconds) < .001 && restored.RefinementDirectoryCount == fast.RefinementDirectoryCount &&
                restored.Root.AllocatedBytes == fast.Root.AllocatedBytes, "snapshots preserve both scan stages and exact allocated totals");
        }
        finally { release.Set(); }

        entered.Reset(); release.Reset();
        scanner = new DiskScanner { BeforeRefinement = (_, token) => { entered.Set(); release.Wait(token); } };
        using var stop = new CancellationTokenSource();
        pending = scanner.ScanAsync(fixture, 2, stop.Token);
        Check(await Task.Run(() => entered.Wait(5000)), "refinement cancellation fixture reaches metadata reading");
        stop.Cancel(); var cancelled = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Check(cancelled.Cancelled && cancelled.Root.FileCount == accurate.Root.FileCount && cancelled.Root.UnknownAllocationCount > 0,
            "Stop cancels refinement while preserving discovered files and explicit unknown allocation");

        string mutationRoot = Path.Combine(workspace, "fast-mutation");
        string dataPath = Path.Combine(mutationRoot, "Data");
        WriteFile(Path.Combine(dataPath, "keep.bin"), 8193); WriteFile(Path.Combine(dataPath, "remove.bin"), 123);
        entered.Reset(); release.Reset();
        scanner = new DiskScanner { BeforeRefinement = (_, token) => { entered.Set(); release.Wait(token); } };
        pending = scanner.ScanAsync(mutationRoot, 1, timeout.Token);
        Check(await Task.Run(() => entered.Wait(5000)), "mutation fixture reaches refinement with discovered nodes");
        try
        {
            var directory = scanner.LiveRoot!.Children.Single();
            var kept = directory.Children.Single(n => n.Name == "keep.bin");
            var removed = directory.Children.Single(n => n.Name == "remove.bin");
            using (scanner.PauseForMutation())
            {
                string renamed = Path.Combine(mutationRoot, "Renamed");
                Directory.Move(dataPath, renamed); scanner.RenameKnownNode(directory, "Renamed");
                File.Move(Path.Combine(renamed, "keep.bin"), Path.Combine(renamed, "keep.zip")); scanner.RenameKnownNode(kept, "keep.zip");
                File.Delete(removed.FullPath); scanner.DeleteKnownNode(removed);
            }
            release.Set(); var changed = await pending;
            Check(changed.IssueCount == 0 && kept.Name == "keep.zip" && kept.UnknownAllocationCount == 0 && kept.AllocatedBytes > 0 &&
                removed.IsDeleted && changed.HasDeletedItems && changed.Root.FileCount == 2,
                "refinement follows renamed folders/files and retains deleted blocks without recreating or rescanning them");
        }
        finally { release.Set(); }

        string changedRoot = Path.Combine(workspace, "between-stages");
        WriteFile(Path.Combine(changedRoot, "changed.bin"), 100); WriteFile(Path.Combine(changedRoot, "missing.bin"), 100);
        entered.Reset(); release.Reset();
        scanner = new DiskScanner { BeforeRefinement = (_, token) => { entered.Set(); release.Wait(token); } };
        pending = scanner.ScanAsync(changedRoot, 1, timeout.Token);
        Check(await Task.Run(() => entered.Wait(5000)), "external-change fixture reaches refinement");
        try
        {
            WriteFile(Path.Combine(changedRoot, "changed.bin"), 200); File.Delete(Path.Combine(changedRoot, "missing.bin"));
            release.Set(); var changed = await pending;
            Check(changed.Root.LogicalBytes == 200 && changed.Root.FileCount == 2 && changed.Root.UnknownAllocationCount == 2 && changed.IssueCount == 2 &&
                changed.Issues.All(i => i.Path.StartsWith(changedRoot, StringComparison.OrdinalIgnoreCase)),
                "files changed or removed between stages keep unknown allocation and explicit path errors instead of invented sizes");
        }
        finally { release.Set(); }

        string focusRoot = Path.Combine(workspace, "refine-focus");
        foreach (string name in new[] { "A", "B", "C" }) WriteFile(Path.Combine(focusRoot, name, "data.bin"), 100);
        entered.Reset(); release.Reset(); int first = 0;
        scanner = new DiskScanner { BeforeRefinement = (_, token) => { if (Interlocked.Increment(ref first) == 1) { entered.Set(); release.Wait(token); } } };
        pending = scanner.ScanAsync(focusRoot, 1, timeout.Token);
        Check(await Task.Run(() => entered.Wait(5000)), "focus-switch fixture starts allocation refinement");
        try
        {
            scanner.FocusOnPath(Path.Combine(focusRoot, "B")); release.Set();
            for (int i = 0; i < 500 && !scanner.FocusedScopeFinished && !pending.IsCompleted; i++) await Task.Delay(5);
            Check(scanner.FocusedScopeFinished && !pending.IsCompleted && DiskScanner.FindNode(scanner.LiveRoot!, Path.Combine(focusRoot, "B"))!.UnknownAllocationCount == 0,
                "navigation during refinement completes the selected folder and pauses outer allocation jobs");
            scanner.FocusOnPath(focusRoot); var finished = await pending;
            Check(finished.Root.UnknownAllocationCount == 0 && finished.NativeDirectoryCount == 4 && finished.RefinementDirectoryCount == 3,
                "returning to the root resumes pending allocation work without repeating discovery or completed refinement");
        }
        finally { release.Set(); scanner.FocusOnPath(focusRoot); }
    }
}
