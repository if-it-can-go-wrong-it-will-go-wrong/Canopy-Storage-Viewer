using Canopy.Core;

internal static partial class Program
{
    private static void CheckSystemCategories(string workspace)
    {
        var root = new DiskNode { Name = @"Z:\", IsDirectory = true, EnumerationFinished = true };
        DiskNode Folder(DiskNode parent, string name)
        {
            var node = new DiskNode { Name = name, Parent = parent, IsDirectory = true, EnumerationFinished = true };
            parent.Children = [..parent.Children, node]; return node;
        }
        DiskNode FileNode(DiskNode parent, string name, int bytes, FileAttributes attributes = FileAttributes.Normal)
        {
            var node = new DiskNode { Name = name, Parent = parent, LogicalBytes = bytes, AllocatedBytes = bytes, FileCount = 1, Attributes = attributes, EnumerationFinished = true };
            parent.Children = [..parent.Children, node]; return node;
        }
        var windows = Folder(root, "Windows"); var system32 = Folder(windows, "System32");
        var systemDll = FileNode(system32, "same.dll", 10);
        var tools = Folder(root, "Tools"); var appDll = FileNode(tools, "same.dll", 20);
        var ordinarySys = FileNode(tools, "driver.sys", 30);
        var pagefile = FileNode(root, "pagefile.sys", 40);
        var attribute = FileNode(tools, "metadata.bin", 50, FileAttributes.System);
        var readOnly = FileNode(tools, "readonly.txt", 60, FileAttributes.ReadOnly);
        var imitation = Folder(tools, "Windows"); var regular = FileNode(imitation, "ordinary.dll", 70);
        var code = FileNode(tools, "source.cs", 80);
        SystemFiles.Reclassify(root);
        foreach (var dir in root.Walk().Where(n => n.IsDirectory).Reverse())
        {
            dir.LogicalBytes = dir.AllocatedBytes = dir.Children.Sum(n => n.LogicalBytes);
            dir.FileCount = dir.Children.Sum(n => n.FileCount);
            dir.DirectoryCount = dir.Children.Sum(n => n.DirectoryCount + (n.IsDirectory ? 1 : 0));
        }
        Check(FileKinds.Category(systemDll) == SystemFiles.Category && FileKinds.Category(pagefile) == SystemFiles.Category && FileKinds.Category(attribute) == SystemFiles.Category,
            "Windows locations, known root files and System attributes identify system data");
        Check(FileKinds.Category(appDll) == "Програми" && FileKinds.Category(ordinarySys) == "Програми" && !SystemFiles.IsSystem(regular) && !SystemFiles.IsSystem(readOnly),
            "DLL/SYS extensions, read-only flags and nested Windows-named project folders do not imply system data");
        Check(SystemFiles.Warning(systemDll) is not null && SystemFiles.Warning(attribute) is not null && SystemFiles.Warning(appDll) is null,
            "system explanations identify the actual path/attribute signal");
        Check(!FileKinds.Groups.Any(g => g.Key == "Розробка / 3D") && FileKinds.Category(code) == "Документи", "unclear Development/3D category is replaced by Windows system data");
        var index = ViewIndex.Build(root, SizeMetric.Logical, new(), default);
        var stats = Statistics.Collect(root, index, default);
        Check(stats.Types.Count(t => t.Extension == ".dll") == 2 && stats.Types.Where(t => t.Category == SystemFiles.Category).Sum(t => t.Bytes) == 100,
            "same-extension system and ordinary files have separate accurate category totals");
        var filtered = ViewIndex.Build(root, SizeMetric.Logical, new() { Category = SystemFiles.Category }, default);
        Check(filtered.Weight(root) == 100 && filtered.Matches(root) == 3, "system color filter uses location and attributes rather than extension alone");
        Check(ViewIndex.Build(root, SizeMetric.Logical, new() { Category = "Розробка / 3D" }, default).Weight(root) == 80,
            "saved legacy Development/3D filters remain readable");
        string snapshot = Path.Combine(workspace, "system-category.canopy");
        Snapshot.Save(new() { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.Zero }, snapshot);
        var loaded = Snapshot.Load(snapshot);
        Check(loaded.Root.Walk().Where(n => !n.IsDirectory).Count(SystemFiles.IsSystem) == 3, "system categories are recomputed correctly when opening older-format snapshots");
    }

    private static async Task CheckMutationPauseAsync(string fixture)
    {
        var scanner = new DiskScanner();
        using var pause = scanner.PauseForMutation();
        using var token = new CancellationTokenSource();
        var pending = Task.Run(() => scanner.ScanAsync(fixture, 1, token.Token));
        for (int i = 0; i < 200 && scanner.LiveRoot is null; i++) await Task.Delay(5);
        Check(scanner.LiveRoot is not null && !pending.IsCompleted && scanner.Progress.Files == 0, "file mutation pauses new directory reads without holding the interface");
        token.Cancel();
        var cancelled = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Check(cancelled.Cancelled && cancelled.Root.FileCount == 0, "Stop cancels a scanner waiting for a file operation");
    }
}
