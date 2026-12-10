using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckSessionAndLiveActionsAsync()
    {
        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is not { Length: > 0 } testData) return;
        string? oldFolder = settings.LastFolder, oldSnapshot = settings.LastSnapshot, oldLoaded = loadedSnapshotPath;
        bool oldStopped = settings.LastLocationStopped;
        var oldRecent = settings.RecentPaths.ToList(); var runner = runScan;
        var oldRename = renameItem; var oldRecycle = recycleItem;
        string settingsPath = Path.Combine(testData, "settings.json");
        string? saved = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;
        int scans = 0;
        static ScanResult Fake(string path)
        {
            var root = new DiskNode { Name = path, IsDirectory = true, FileCount = 1, DirectoryCount = 1, LogicalBytes = 100, EnumerationFinished = true };
            var nested = new DiskNode { Name = "nested", Parent = root, IsDirectory = true, FileCount = 1, LogicalBytes = 100, EnumerationFinished = true };
            nested.Children = [new() { Name = "file.bin", Parent = nested, FileCount = 1, LogicalBytes = 100, EnumerationFinished = true }];
            root.Children = [nested];
            return new() { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.Zero };
        }
        try
        {
            runScan = (_, path, _, _) => { scans++; return Task.FromResult(Fake(path)); };
            await ScanPathAsync(@"C:\Canopy-session-fixture");
            await NavigateAsync(result!.Root.Children[0]);
            string last = current!.FullPath;
            settings.Save();
            Expect(AppSettings.Load().LastFolder == last, "Nested last folder was not persisted.");
            ShowHome(); await RestoreLastLocationAsync();
            Expect(scans == 2 && current?.FullPath == last, "Restart restored the scan root instead of the last nested folder.");
            StopAllWork(); ShowHome(); await RestoreLastLocationAsync();
            Expect(scans == 2 && backgroundStopped && AddressBox.Text == last, "Restart resumed reading after Stop.");
            await ScanPathAsync(@"G:\Canopy-explicit-start");
            Expect(scans == 3 && !settings.LastLocationStopped && current?.FullPath == @"G:\Canopy-explicit-start", "An explicit path did not override the saved stopped location.");
            string snapshot = Path.Combine(testData, "restore-fixture.canopy");
            Snapshot.Save(result!, snapshot);
            string nestedPath = result!.Root.Children[0].FullPath;
            settings.LastFolder = nestedPath; settings.LastSnapshot = snapshot; settings.LastLocationStopped = false;
            ShowHome(); await RestoreLastLocationAsync();
            Expect(scans == 3 && result?.FromSnapshot == true && current?.FullPath == nestedPath, "Snapshot restart rescanned the disk or lost the nested folder.");
            settings.LastSnapshot = Path.Combine(testData, "does-not-exist.canopy");
            ShowHome(); await RestoreLastLocationAsync();
            Expect(scans == 3 && current is null, "Missing saved snapshot caused a hidden scan or reused old data.");

            string fixture = Path.Combine(testData, "live-actions-fixture");
            Directory.CreateDirectory(Path.Combine(fixture, "folder"));
            File.WriteAllText(Path.Combine(fixture, "folder", "one.txt"), "One");
            File.WriteAllText(Path.Combine(fixture, "folder", "two.txt"), "Two");
            var engine = new DiskScanner(); var finished = await engine.ScanAsync(fixture, 1, CancellationToken.None);
            var preview = engine.Preview()!;
            scanner = engine; scanning = true; result = null; current = null; backgroundStopped = false;
            var index = ViewIndex.Build(preview, SizeMetric.Logical, new(), default);
            await Map.SetAsync(preview, index, settings, CancellationToken.None);
            var file = preview.Walk().First(n => !n.IsDirectory);
            SelectNode(file);
            Expect(ActionPanel.IsEnabled && FileActionsAllowed() && FileActionScan()?.Root == finished.Root, "Live preview file actions stayed disabled.");
            SetFileOperation(true); Expect(!ActionPanel.IsEnabled, "Concurrent file actions remained enabled."); SetFileOperation(false);
            var actionScan = FileActionScan()!; string oldPath = file.FullPath;
            var target = MutationTarget.Capture(file, actionScan);
            renameItem = (_, _) => Task.FromException(new IOException("Synthetic rename failure"));
            try { await RenameAndKeepMapAsync(file, actionScan, "failed.bin", target); throw new InvalidOperationException("Rename failure was swallowed."); }
            catch (IOException) { }
            Expect(file.FullPath == oldPath, "Failed live rename changed metadata.");
            renameItem = oldRename;
            await RenameAndKeepMapAsync(file, actionScan, "renamed.bin", target);
            var actual = DiskScanner.FindNode(finished.Root, file.FullPath);
            Expect(actual is not null && actual.Name == "renamed.bin" && engine.Preview()!.Walk().Any(n => n.Name == "renamed.bin") && scans == 3,
                "Live rename was lost in the scanner/preview or restarted scanning.");
            recycleItem = confirmed => { confirmed.Revalidate(); return Task.CompletedTask; };
            await DeleteAndKeepMapAsync(file, actionScan, MutationTarget.Capture(file, actionScan));
            Expect(file.IsDeleted && actual!.IsDeleted && finished.Root.HasDeletedDescendants && !ActionPanel.IsEnabled && scans == 3,
                "Live deletion did not persist into the final tree or restarted scanning.");
            scanning = false; scanner = null; result = finished; finished.HasDeletedItems = finished.Root.HasDeletedDescendants;
            await NavigateAsync(finished.Root);
            SelectNode(actual);
            Expect(!ActionPanel.IsEnabled && finished.HasDeletedItems && Map.CurrentLayout.Tiles.Any(t => t.Node.IsDeleted), "Final scan revived a deleted preview object.");
        }
        finally
        {
            runScan = runner; renameItem = oldRename; recycleItem = oldRecycle;
            settings.LastFolder = oldFolder; settings.LastSnapshot = oldSnapshot; settings.LastLocationStopped = oldStopped; settings.RecentPaths = oldRecent;
            loadedSnapshotPath = oldLoaded; ShowHome(); RecentList.ItemsSource = oldRecent.ToArray();
            if (saved is not null) File.WriteAllText(settingsPath, saved);
        }
    }
}
