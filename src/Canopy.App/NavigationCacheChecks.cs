using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckLiveNavigationAndCacheAsync()
    {
        long clock = 0;
        var cache = new SessionCache<string, object>(100, 2, TimeSpan.FromSeconds(5), () => clock);
        cache.Set("a", new(), 40); cache.Set("b", new(), 40); cache.TryGet("a", out _); cache.Set("c", new(), 40);
        Expect(!cache.TryGet("b", out _) && cache.TryGet("a", out _) && cache.EstimatedBytes <= 100, "Navigation cache did not evict the least recently used entry.");
        cache.Set("large", new(), 101); Expect(!cache.TryGet("large", out _), "Oversized cache entry exceeded the memory budget.");
        clock = 5001; cache.TrimExpired(); Expect(cache.Count == 0 && cache.EstimatedBytes == 0, "Expired cache entries remained retained.");
        cache.Set("a", new(), 40); cache.Clear(); Expect(cache.Count == 0, "Session cleanup retained navigation data.");

        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is not { Length: > 0 } data) return;
        string fixture = Path.Combine(data, "navigation-fixture"), branch = Path.Combine(fixture, "SteamLibrary");
        Directory.CreateDirectory(Path.Combine(branch, "steamapps", "common", "Game", "Data", "VirtualTextures"));
        Directory.CreateDirectory(Path.Combine(fixture, "Other"));
        File.WriteAllText(Path.Combine(branch, "steamapps", "common", "Game", "Data", "VirtualTextures", "textures.pak"), new string('x', 100));
        File.WriteAllText(Path.Combine(fixture, "Other", "other.txt"), "Other");
        var runner = runScan; Task? scanTask = null; int scans = 0;
        try
        {
            runScan = (engine, path, workers, token) => { scans++; engine.FocusOnPath(branch); return Task.Run(() => engine.ScanAsync(path, 2, token)); };
            scanTask = ScanPathAsync(fixture);
            for (int i = 0; i < 500 && scanner?.FocusedScopeFinished != true; i++) await Task.Delay(10);
            Expect(scanner?.FocusedScopeFinished == true && !scanTask.IsCompleted, "Live navigation fixture did not retain unfinished outer work.");
            await ShowProgressAsync();
            Expect(!ScanActivity.IsIndeterminate, "Activity animation continued after the focused folder finished.");
            var engine = scanner!; var sourceRoot = engine.LiveRoot!;
            var folder = DiskScanner.FindNode(sourceRoot, branch)!;
            var readFile = folder.Walk().Single(n => !n.IsDirectory);
            for (int i = 0; i < 200 && previewUpdating; i++) await Task.Delay(10);
            await ShowProgressAsync(force: true);
            var row = FilesGrid.Items.Cast<FileRow>().Single(r => r.Node.Name == "SteamLibrary");
            await ClickFolderRowAsync(row.Node, 2);
            Expect(current?.FullPath == branch && Map.Root?.FullPath == branch && AddressBox.Text == branch && scanner == engine && scans == 1,
                "Folder contents double-click did not open the live folder using the same scanner.");
            Expect(FilesGrid.Items.Cast<FileRow>().Single().Node.Name == "steamapps", "Live folder table shows another directory's contents.");
            Expect(LargestGrid.Items.Cast<FileRow>().Any(r => r.Node.Name == "textures.pak"), "Largest files were missing during live reading.");
            await NavigateAsync(sourceRoot);
            await scanTask.WaitAsync(TimeSpan.FromSeconds(10));
            Expect(scans == 1 && result?.Root.FileCount == 2 && ReferenceEquals(DiskScanner.FindNode(result.Root, readFile.FullPath), readFile),
                "Returning to the disk reread the opened folder or lost discovered data.");
            Expect(result!.NativeDirectoryCount == result.Root.DirectoryCount + 1, "A completed directory was enumerated more than once after resuming.");
        }
        finally
        {
            StopAllWork();
            if (scanTask is not null) await scanTask.WaitAsync(TimeSpan.FromSeconds(10));
            runScan = runner; liveView = null; ShowHome();
        }
    }
}
