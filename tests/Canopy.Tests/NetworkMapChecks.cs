using Canopy.Core;

internal static partial class Program
{
    private static void CheckTinyFileGroups()
    {
        var root = new DiskNode { Name = "root", IsDirectory = true, EnumerationFinished = true };
        var tiny = new DiskNode { Name = "tiny", Parent = root, IsDirectory = true, EnumerationFinished = true };
        tiny.Children = Enumerable.Range(0, 5000).Select(i => new DiskNode
        {
            Name = i + (i % 2 == 0 ? ".txt" : ".jpg"), Parent = tiny, LogicalBytes = 1, FileCount = 1
        }).ToArray();
        tiny.LogicalBytes = tiny.FileCount = tiny.Children.Length;
        var big = new DiskNode { Name = "big.bin", Parent = root, LogicalBytes = 100000, FileCount = 1 };
        root.Children = [big, tiny]; root.LogicalBytes = big.LogicalBytes + tiny.LogicalBytes; root.FileCount = tiny.FileCount + 1;
        var index = ViewIndex.Build(root, SizeMetric.Logical, new(), default);
        var grouped = TreemapLayout.Build(root, index, 160, 100, SortMode.SizeDescending, default, groupTinyFiles: true);
        Check(grouped.Tiles.Count == 3 && grouped.Tiles.Count(t => t.Node == tiny && t.GroupedFiles == 2500 && t.Bytes == 2500) == 2 &&
            grouped.Tiles.Where(t => t.IsGroup).Select(t => t.GroupCategory).Distinct().Count() == 2,
            "subpixel files collapse by folder and category before packing; a large sibling stays a file");
        Check(grouped.Tiles.Sum(t => t.Bytes) == root.LogicalBytes && grouped.Tiles.All(t =>
            Math.Abs(t.Bounds.Area - 16000d * t.Bytes / root.LogicalBytes) < 1e-8), "grouped map preserves exact byte weights and proportional areas");
        var zoom = TreemapLayout.Build(tiny, index, 400, 400, SortMode.SizeDescending, default, groupTinyFiles: true);
        Check(zoom.Tiles.Count == tiny.FileCount && zoom.Tiles.All(t => !t.IsGroup), "zooming into the folder reveals every file at the new scale");
    }

    private static async Task CheckBranchRefreshAsync(string workspace)
    {
        string root = Path.Combine(workspace, "refresh-tree");
        string branch = Path.Combine(root, "A"), sibling = Path.Combine(root, "B");
        string disappearing = Path.Combine(branch, "gone.dat"), keep = Path.Combine(sibling, "still.dat");
        WriteFile(disappearing, 123456);
        Directory.CreateDirectory(sibling);
        Check(CreateHardLinkW(keep, disappearing, IntPtr.Zero), "create hard link across refresh branches");
        var before = await new DiskScanner().ScanAsync(root, 1, default);
        var oldBranch = DiskScanner.FindNode(before.Root, branch)!;
        var retained = DiskScanner.FindNode(before.Root, keep)!;
        File.Delete(disappearing);
        WriteFile(Path.Combine(branch, "new-folder", "new.dat"), 55000);
        var fresh = await new DiskScanner().ScanAsync(branch, 1, default);
        var plan = new BranchRefresh(before, oldBranch, fresh, default);
        Check(ReferenceEquals(DiskScanner.FindNode(before.Root, branch), oldBranch) && before.Root.FileCount == 2 && before.DuplicateLinkCount == 1,
            "refresh preparation leaves the displayed tree intact");
        var updated = plan.Commit();
        var groundTruth = await new DiskScanner().ScanAsync(root, 1, default);
        Check(ReferenceEquals(updated.Root, before.Root) && ReferenceEquals(DiskScanner.FindNode(updated.Root, keep), retained) &&
            DiskScanner.FindNode(updated.Root, disappearing) is null && DiskScanner.FindNode(updated.Root, Path.Combine(branch, "new-folder", "new.dat")) is not null,
            "refresh replaces only the opened subtree and reconciles external deletion and creation");
        Check(updated.Root.LogicalBytes == groundTruth.Root.LogicalBytes && updated.Root.AllocatedBytes == groundTruth.Root.AllocatedBytes &&
            updated.Root.FileCount == groundTruth.Root.FileCount && updated.Root.DirectoryCount == groundTruth.Root.DirectoryCount &&
            !retained.IsDuplicateLink && retained.AllocatedBytes > 0 && updated.DuplicateLinkCount == groundTruth.DuplicateLinkCount,
            "refreshed parent totals match a full rescan, including the surviving cross-folder hard link");
    }
}
