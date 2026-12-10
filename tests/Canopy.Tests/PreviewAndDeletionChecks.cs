using Canopy.Core;

internal static partial class Program
{
    private static void CheckPreviewAndDeletedState(DiskScanner scanner, ScanResult scan, string workspace)
    {
        var preview = scanner.Preview()!;
        Check(!ReferenceEquals(preview, scan.Root) && preview.Walk().Count() == scan.Root.Walk().Count(), "scan preview contains all discovered descendants in its own tree");
        Check(preview.LogicalBytes == scan.Root.LogicalBytes && preview.AllocatedBytes == scan.Root.AllocatedBytes && preview.FileCount == scan.Root.FileCount,
            "preview totals include the published files exactly once");
        Check(preview.Walk().Where(n => n.Parent is not null).All(n => n.Parent!.Children.Contains(n)), "preview files retain the correct folder hierarchy");
        var leaves = preview.Walk().Where(n => !n.IsDirectory).ToArray();
        Check(leaves.SequenceEqual(scan.Root.Walk().Where(n => !n.IsDirectory)), "preview shares file metadata instead of retaining a second file tree");
        Check(ReferenceEquals(preview, scanner.Preview()) && leaves.SequenceEqual(scanner.Preview()!.Walk().Where(n => !n.IsDirectory)),
            "unchanged previews reuse their tree and file objects instead of recopying all files");
        var folder = scan.Root.Children.First(n => n.IsDirectory && !n.IsLink);
        var savedChildren = folder.Children;
        _ = scanner.LargestInPreview(preview);
        var extra = new DiskNode { Name = "preview-only.bin", Parent = folder, LogicalBytes = 7, AllocatedBytes = 16, FileCount = 1, EnumerationFinished = true };
        folder.Children = [..savedChildren, extra];
        try
        {
            var next = scanner.Preview()!;
            Check(ReferenceEquals(next, preview) && next.LogicalBytes == scan.Root.LogicalBytes + 7 && next.FileCount == scan.Root.FileCount + 1,
                "incremental preview appends newly published entries without losing previous sizes");
            var index = ViewIndex.Build(next, SizeMetric.Logical, new(), default);
            Check(scanner.LargestInPreview(next).Select(n => n.LogicalBytes).SequenceEqual(Statistics.Largest(next, index, default).Select(n => n.LogicalBytes)),
                "live top-100 incorporates newly published nested files without rebuilding earlier entries");
            var focused = next.Children.Single(n => n.Identity == folder);
            Check(scanner.LargestInPreview(focused).All(n => Paths.IsWithin(n.FullPath, folder.FullPath)) &&
                scanner.LargestInPreview(next).Select(n => n.LogicalBytes).SequenceEqual(Statistics.Largest(next, index, default).Select(n => n.LogicalBytes)),
                "live top-100 changes scope with folder navigation and restores root results");
            var layout = TreemapLayout.Build(next, index, 800, 500, SortMode.SizeDescending, default);
            Check(layout.Tiles.All(t => !t.IsGroup) && layout.Tiles.Any(t => t.Node.Name == extra.Name), "new nested files appear as individual preview blocks");
            var batch = Enumerable.Range(1, 120).Select(i => new DiskNode
                { Name = $"batch-{i}.bin", Parent = folder, LogicalBytes = i, FileCount = 1 });
            folder.Children = [..folder.Children, ..batch];
            next = scanner.Preview()!;
            var expected = next.Walk().Where(n => !n.IsDirectory).Select(n => n.LogicalBytes).OrderDescending().Take(100);
            Check(scanner.LargestInPreview(next).Select(n => n.LogicalBytes).SequenceEqual(expected),
                "incremental preview retains exactly the 100 largest files after a large batch");
        }
        finally { folder.Children = savedChildren; }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { scanner.Preview(cancelled.Token); throw new Exception("Preview ignored cancellation"); }
        catch (OperationCanceledException) { Check(true, "incremental preview honors Stop before doing work"); }

        var file = scan.Root.Walk().First(n => !n.IsDirectory);
        file.IsDeleted = true;
        try
        {
            string path = Path.Combine(workspace, "deleted-state.canopy");
            Snapshot.Save(scan, path); var restored = Snapshot.Load(path);
            Check(restored.HasDeletedItems && restored.Root.HasDeletedDescendants && restored.Root.Walk().Single(n => n.FullPath == file.FullPath).IsDeleted && restored.Root.LogicalBytes == scan.Root.LogicalBytes,
                "saved snapshots preserve deleted markers and original scan sizes");
            string csv = Path.Combine(workspace, "deleted-state.csv");
            Snapshot.ExportCsv(scan.Root, ViewIndex.Build(scan.Root, SizeMetric.Logical, new(), default), csv);
            Check(File.ReadAllText(csv).Contains("\"Deleted\""), "CSV explicitly identifies deleted entries");
            try { Paths.ValidateMutation(file, scan); throw new Exception("Deleted node allowed mutation"); }
            catch (InvalidOperationException) { Check(true, "deleted objects cannot be mutated again"); }
        }
        finally { file.IsDeleted = false; }
    }
}
