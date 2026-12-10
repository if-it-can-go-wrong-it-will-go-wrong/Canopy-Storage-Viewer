using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Canopy.Core;
using Microsoft.Win32.SafeHandles;

internal static partial class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize, IntPtr output, uint outputSize, out uint result, IntPtr overlap);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);
    private static int passed;
    private static readonly List<string> checks = [];
    private static void Check(bool condition, string name)
    { if (!condition) throw new Exception("FAILED: " + name); passed++; checks.Add("PASS " + name); Console.WriteLine("PASS " + name); }
    private static void WriteFile(string path, int length)
    { Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var f = File.Create(path); var data = new byte[length]; Random.Shared.NextBytes(data); f.Write(data); }
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[0] == "--scan")
            {
                var scanner = new DiskScanner();
                var r = await scanner.ScanAsync(args[1], args.Length > 2 ? int.Parse(args[2]) : 0, CancellationToken.None);
                Console.WriteLine(JsonSerializer.Serialize(new { r.Root.LogicalBytes, r.Root.AllocatedBytes, r.Root.FileCount, r.Root.DirectoryCount,
                    r.Root.UnknownAllocationCount, r.IssueCount, r.LinkCount, r.DuplicateLinkCount, r.NativeDirectoryCount, r.FallbackDirectoryCount,
                    Seconds = r.Elapsed.TotalSeconds, r.Volume }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            if (args.Length >= 2 && args[0] == "--inspect")
            {
                NativeDirectory.Read(Paths.Normalize(args[1]), e => Console.WriteLine(JsonSerializer.Serialize(new { e.Name, e.Length, e.Allocated,
                    e.Attributes, e.ReparseTag, e.Id, Compressed = GetCompressedFileSizeW(Path.Combine(args[1], e.Name), out var high), High = high })), CancellationToken.None);
                return 0;
            }
            if (args.Length >= 2 && args[0] == "--probe")
            {
                int count = 0; long logical = 0, allocated = 0; bool ids = false;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var watch = Stopwatch.StartNew();
                var native = NativeDirectory.Read(Paths.Normalize(args[1]), e => { count++; logical += e.Length; allocated += e.Allocated; ids |= e.Id != default; }, cts.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { Native = native, Count = count, Logical = logical, Allocated = allocated, HasIds = ids, Seconds = watch.Elapsed.TotalSeconds }));
                return 0;
            }
            var workspace = Path.GetFullPath(args.Length > 0 ? args[0] : "test-work");
            Directory.CreateDirectory(workspace);
            var root = Path.Combine(workspace, "fixture-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(root);
            WriteFile(Path.Combine(root, "Документи", "Звіт & план.txt"), 12345);
            WriteFile(Path.Combine(root, "Фото", "photo.jpg"), 50000);
            WriteFile(Path.Combine(root, "Фото", "photo2.png"), 70000);
            WriteFile(Path.Combine(root, "Архіви", "backup.zip"), 110000);
            WriteFile(Path.Combine(root, "Порожній.txt"), 0);
            Directory.CreateDirectory(Path.Combine(root, "Порожня папка"));
            var hidden = Path.Combine(root, "hidden.bin"); WriteFile(hidden, 333);
            File.SetAttributes(hidden, FileAttributes.Hidden);
            var linkFile = Path.Combine(root, "Фото", "photo-link.jpg");
            Check(CreateHardLinkW(linkFile, Path.Combine(root, "Фото", "photo.jpg"), IntPtr.Zero), "create fixture hard link");
            var longDir = Path.Combine(root, new string('x', 90), new string('y', 90), new string('z', 90));
            WriteFile(Path.Combine(longDir, "довгий.txt"), 777);
            var sparse = Path.Combine(root, "sparse.bin");
            using (var f = File.Create(sparse))
            {
                Check(DeviceIoControl(f.SafeFileHandle, 0x000900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero), "create sparse fixture");
                f.SetLength(512L * 1024 * 1024); f.Write(new byte[4096]); f.Flush(true);
            }
            bool symbolic = false;
            try { Directory.CreateSymbolicLink(Path.Combine(root, "cycle"), root); symbolic = true; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { Console.WriteLine("SKIP symbolic-link fixture: " + ex.Message); }
            var fixtureScanner = new DiskScanner();
            var scan = await fixtureScanner.ScanAsync(root, 4, CancellationToken.None);
            CheckPreviewAndDeletedState(fixtureScanner, scan, workspace);
            await CheckMemoryAndRecycleAsync(root);
            await CheckFastScanAsync(root, workspace);
            CheckSystemCategories(workspace);
            await CheckMutationPauseAsync(root);
            await CheckMutationTargetsAsync(workspace);
            CheckFilterPaths();
            await CheckDriveProbesAsync();
            await CheckScanFocusAsync(workspace);
            long expected = 12345 + 50000 + 70000 + 110000 + 333 + 50000 + 777 + 512L * 1024 * 1024;
            Check(scan.Root.LogicalBytes == expected, "logical byte sum including hard-link names");
            Check(scan.Root.FileCount == 9, "file count including zero and hidden files");
            Check(scan.IssueCount == 0, "accessible fixture has no scan issues");
            Check(scan.NativeDirectoryCount >= 7, "native directory batching used");
            Check(scan.Root.UnknownAllocationCount == 0, "native allocated size is known");
            Check(scan.DuplicateLinkCount == 1, "hard-link storage counted once");
            Check(scan.Root.Walk().Single(n => n.Name == "sparse.bin").AllocatedBytes < 1024 * 1024, "sparse allocation differs from logical size");
            Check(scan.Root.AllocatedBytes < 2 * 1024 * 1024, "allocated total does not count sparse holes");
            Check(scan.Root.Walk().Single(n => n.Name == "довгий.txt").LogicalBytes == 777, "long Unicode path scanned");
            Check(scan.Root.Walk().Single(n => n.Name == "Порожній.txt").LogicalBytes == 0, "empty file retained");
            if (symbolic) Check(scan.LinkCount == 1 && scan.Root.Walk().Single(n => n.Name == "cycle").Children.Length == 0, "symlink cycle skipped");
            var total = scan.Root.Children.Sum(n => n.LogicalBytes);
            Check(total == scan.Root.LogicalBytes, "directory totals equal child totals");
            foreach (var dir in scan.Root.Walk().Where(n => n.IsDirectory))
                if (dir.Children.Sum(n => n.LogicalBytes) != dir.LogicalBytes) throw new Exception("Directory aggregate mismatch");
            Check(true, "all nested folder totals verified");
            var index = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { Include = "*.jpg;*.png" }, CancellationToken.None);
            Check(index.Weight(scan.Root) == 170000 && index.Matches(scan.Root) == 3, "multiple include patterns");
            var hide = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { HideHidden = true }, CancellationToken.None);
            Check(hide.Weight(scan.Root) == expected - 333, "hidden file filtering");
            var exclude = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { Exclude = "Фото" }, CancellationToken.None);
            Check(exclude.Weight(scan.Root) == expected - 170000, "folder exclusion propagates to children");
            var search = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { Search = "Документи" }, CancellationToken.None);
            Check(search.Weight(scan.Root) == 12345, "search matches folder components");
            var sizes = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { MinBytes = 50000, MaxBytes = 70000 }, CancellationToken.None);
            Check(sizes.Weight(scan.Root) == 170000, "inclusive size range");
            var noDates = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { ModifiedAfterUtc = DateTime.UtcNow.AddDays(1) }, CancellationToken.None);
            Check(noDates.Weight(scan.Root) == 0, "modified-date range");
            var zero = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { MaxBytes = 0 }, CancellationToken.None);
            Check(zero.Matches(scan.Root) == 1 && zero.Visible(scan.Root.Walk().Single(n => n.Name == "Порожній.txt")), "zero-size match remains visible in table");
            var extension = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { Extension = ".png" }, CancellationToken.None);
            Check(extension.Weight(scan.Root) == 70000 && extension.Matches(scan.Root) == 1, "exact extension filter");
            var noExtension = ViewIndex.Build(scan.Root, SizeMetric.Logical, new FilterSpec { Extension = "" }, CancellationToken.None);
            Check(noExtension.Matches(scan.Root) == 0, "extensionless filter does not match all files");
            Check(Display.TryBytes("1.5 GiB", out var parsed) && parsed == 1610612736, "binary size parsing");
            Check(Display.TryBytes("2,5 МіБ", out parsed) && parsed == 2621440, "Ukrainian size parsing");
            Check(!Display.TryBytes("-1", out _) && !Display.TryBytes("2wat", out _) && !Display.TryBytes("1e309", out _), "invalid size inputs rejected");
            var allIndex = ViewIndex.Build(scan.Root, SizeMetric.Logical, new(), CancellationToken.None);
            var stats = Statistics.Collect(scan.Root, allIndex, CancellationToken.None);
            Check(stats.Types.Sum(t => t.Bytes) == expected && stats.Types.Sum(t => t.Files) == 9, "type summary conserves bytes and file count");
            Check(stats.Largest[0].Name == "sparse.bin", "largest-files ordering");
            var rng = new Random(42);
            for (int trial = 0; trial < 70; trial++)
            {
                var weights = Enumerable.Range(0, 1 + trial).Select(_ => (double)rng.Next(1, 1000000)).ToArray();
                var rects = TreemapLayout.Partition(weights, new MapRect(0, 0, 1200, 650));
                Check(Math.Abs(rects.Sum(r => r.Area) - 1200d * 650) < .001, $"treemap conserves area n={weights.Length}");
                for (int i = 0; i < rects.Length; i++)
                {
                    if (Math.Abs(rects[i].Area / (1200 * 650d) - weights[i] / weights.Sum()) > 1e-8)
                        throw new Exception("Treemap is not proportional");
                    if (rects[i].X < -.001 || rects[i].Y < -.001 || rects[i].X + rects[i].Width > 1200.001 || rects[i].Y + rects[i].Height > 650.001)
                        throw new Exception("Treemap rectangle out of bounds");
                    for (int j = 0; j < i; j++)
                    {
                        var w = Math.Min(rects[i].X + rects[i].Width, rects[j].X + rects[j].Width) - Math.Max(rects[i].X, rects[j].X);
                        var h = Math.Min(rects[i].Y + rects[i].Height, rects[j].Y + rects[j].Height) - Math.Max(rects[i].Y, rects[j].Y);
                        if (w > .00001 && h > .00001) throw new Exception("Treemap overlap");
                    }
                }
            }
            Check(true, "randomized treemap proportionality, containment and non-overlap");
            CheckCushionsAndLargeMaps(workspace);
            await CheckBranchRefreshAsync(workspace);
            await CheckScanResumeAsync(workspace);
            CheckAiQuestions();
            var snapshotPath = Path.Combine(workspace, "roundtrip.canopy");
            Snapshot.Save(scan, snapshotPath); var loaded = Snapshot.Load(snapshotPath);
            Check(loaded.FromSnapshot && loaded.Root.LogicalBytes == expected && loaded.Root.FileCount == 9, "snapshot round trip preserves totals and is read-only");
            Check(loaded.Root.Walk().Any(n => n.Name == "Звіт & план.txt"), "snapshot preserves Unicode and ampersand");
            try { Paths.ValidateMutation(loaded.Root.Children[0], loaded); throw new Exception("Mutation allowed"); }
            catch (InvalidOperationException) { Check(true, "snapshot mutation blocked"); }
            try { Paths.ValidateMutation(scan.Root, scan); throw new Exception("Root mutation allowed"); }
            catch (InvalidOperationException) { Check(true, "scan-root mutation blocked"); }
            Check(!Paths.IsWithin(root + "-sibling\\item", root), "sibling path prefix not accepted");
            Check(!Paths.IsSafeName("..") && !Paths.IsSafeName("a\\b") && Paths.IsSafeName("Звіт.txt"), "unsafe path components rejected");
            var csv = Path.Combine(workspace, "report.csv"); Snapshot.ExportCsv(scan.Root, index, csv);
            Check(File.ReadAllText(csv).Contains("photo-link.jpg") && !File.ReadAllText(csv).Contains("sparse.bin"), "CSV respects filters");
            var malicious = Path.Combine(workspace, "malicious.canopy");
            string[] lines;
            using (var z = new GZipStream(File.OpenRead(snapshotPath), CompressionMode.Decompress))
            using (var reader = new StreamReader(z)) lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var obj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(lines[2])!;
            var injection = JsonSerializer.Deserialize<Dictionary<string, object>>(lines[2])!;
            injection["Name"] = "..\\outside"; lines[2] = JsonSerializer.Serialize(injection);
            using (var z = new GZipStream(File.Create(malicious), CompressionLevel.Fastest))
            using (var writer = new StreamWriter(z)) foreach (var line in lines) writer.WriteLine(line);
            try { Snapshot.Load(malicious); throw new Exception("Traversal accepted"); }
            catch (InvalidDataException) { Check(true, "snapshot path traversal rejected"); }
            var missing = await new DiskScanner().ScanAsync(Path.Combine(root, "missing"), 2, CancellationToken.None);
            Check(missing.IssueCount == 1 && missing.Root.Issue is not null, "missing directory reported instead of silent zero");
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                try { await new DiskScanner().ScanAsync(root, 4, cancelled.Token); throw new Exception("Pre-cancel ignored"); }
                catch (OperationCanceledException) { Check(true, "pre-cancellation honored"); }
            }
            var benchmarkRoot = Path.Combine(workspace, "benchmark-" + Guid.NewGuid().ToString("N")[..8]);
            const int folders = 100, perFolder = 120;
            for (int d = 0; d < folders; ++d)
            {
                var folder = Path.Combine(benchmarkRoot, $"folder-{d:D3}"); Directory.CreateDirectory(folder);
                for (int f = 0; f < perFolder; ++f) WriteFile(Path.Combine(folder, $"file-{f:D3}.dat"), 128);
            }
            var runs = new List<object>();
            foreach (int workers in new[] { 1, 4, 8 })
            {
                var r = await new DiskScanner().ScanAsync(benchmarkRoot, workers, CancellationToken.None);
                Check(r.Root.FileCount == folders * perFolder && r.Root.LogicalBytes == folders * perFolder * 128, $"12k-file benchmark totals, {workers} workers");
                runs.Add(new { Workers = workers, Seconds = r.Elapsed.TotalSeconds, Files = r.Root.FileCount, Native = r.NativeDirectoryCount, Errors = r.IssueCount });
            }
            using (var cancelling = new CancellationTokenSource())
            {
                var task = new DiskScanner().ScanAsync(benchmarkRoot, 1, cancelling.Token);
                cancelling.CancelAfter(1);
                var partial = await task;
                Check(partial.Cancelled || partial.Root.FileCount == 12000, "in-flight cancellation returns honest partial result");
            }
            var report = new { Checks = passed, Fixture = root, Benchmark = runs, SparseAllocated = scan.Root.Walk().Single(n => n.Name == "sparse.bin").AllocatedBytes,
                FixtureLogical = scan.Root.LogicalBytes, FixtureAllocated = scan.Root.AllocatedBytes, SymbolicLinkTest = symbolic };
            File.WriteAllText(Path.Combine(workspace, "test-results.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllLines(Path.Combine(workspace, "test-results.txt"), checks);
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
