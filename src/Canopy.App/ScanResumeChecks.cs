using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckScanResumeWorkflowAsync(string png)
    {
        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is not { Length: > 0 } testData) return;
        var savedRunner = runScan;
        var originalStore = checkpointStore;
        var originalRoot = settings.PendingScanRoot;
        var originalFolder = settings.LastFolder;
        var originalSnapshot = settings.LastSnapshot;
        var recent = settings.RecentPaths.ToList();
        bool originalStopped = settings.LastLocationStopped;
        var data = Path.Combine(testData, "resume-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(data, "first");
        string other = Path.Combine(data, "second");
        var checkpointDirectory = Path.Combine(data, "cache");
        var store = new ScanCheckpointStore(checkpointDirectory);
        checkpointStore = store;
        foreach (var branch in new[] { "A", "B", "C" })
        {
            string folder = Path.Combine(path, branch);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, branch + ".bin"), new byte[8193]);
        }
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "file.txt"), "Second disk fixture");
        string identity = ScanCheckpointIdentity.Read(path, default) ?? throw new InvalidOperationException("No identity for the local test volume.");
        string filename = store.Target(path, identity);
        int branches = 0;
        int prompts = 0;
        bool interrupt = true;
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new List<string>();
        try
        {
            runScan = (engine, requested, _, token) => Task.Run(async () =>
            {
                if (Paths.Equal(requested, path))
                {
                    engine.BeforeDirectoryRead = (node, stop) =>
                    {
                        if (!interrupt) { reads.Add(node.FullPath); return; }
                        if (node.Parent is null || ++branches != 2) return;
                        paused.TrySetResult();
                        stop.WaitHandle.WaitOne();
                        stop.ThrowIfCancellationRequested();
                    };
                }
                return await engine.ScanAsync(requested, 1, token);
            });
            resumePrompt = _ => { prompts++; return ResumeChoice.Cancel; };
            var scan = ScanPathAsync(path);
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await ScanPathAsync(other);
            await scan;
            if (pendingCheckpoints.TryGetValue(filename, out var write)) await write;

            var partial = store.Load(filename, path, default);
            Expect(partial is not null && partial.Cancelled && partial.Root.FileCount == 1, "Switching did not persist completed work.");
            interrupt = false;
            await ScanPathAsync(path);
            Expect(prompts == 0 && reads.Count == 2 && result?.Root.FileCount == 3 && ResumeNotice.Visibility == Visibility.Visible &&
                store.GetSavedAt(filename) is null, "Returning to the drive did not resume automatically or left the completed cache behind.");
            RootVisual.UpdateLayout();
            SaveVisual(RootVisual, png + ".scan-resume.png", 1460, 940);

            // Write the same checkpoint without an entry in this session's cache history.
            Expect(store.Save(filename, partial!, default) is not null, "Could not seed a previous-session checkpoint.");
            await ScanPathAsync(path);
            Expect(prompts == 1 && backgroundStopped && reads.Count == 2 && File.Exists(filename),
                "A previous-session checkpoint resumed without confirmation, or cancelling discarded it.");

            resumePrompt = _ => { prompts++; return ResumeChoice.Continue; };
            reads.Clear();
            await ScanPathAsync(path);
            Expect(prompts == 2 && reads.Count == 2 && result?.Root.FileCount == 3 && !File.Exists(filename),
                "After confirmation, the previous session did not resume from the saved directory frontier.");

            Expect(store.Save(filename, partial!, default) is not null, "Could not seed the start-over fixture.");
            resumePrompt = _ => { prompts++; return ResumeChoice.Restart; };
            reads.Clear();
            await ScanPathAsync(path);
            Expect(prompts == 3 && reads.Count == 4 && reads.Contains(path) && ResumeNotice.Visibility == Visibility.Collapsed &&
                !File.Exists(filename), "Starting over reused the checkpoint or showed a resume notice.");

            await CheckCloseSavesScanAsync(path, filename, store);
            store.Remove(filename);
            Expect(store.Save(filename, partial!, default) is not null, "Could not seed expiry fixture.");
            File.SetLastWriteTimeUtc(filename, DateTime.UtcNow - ScanCheckpointStore.Lifetime - TimeSpan.FromMinutes(1));
            await Task.Run(store.Cleanup);
            Expect(!File.Exists(filename) && store.GetSavedAt(filename) is null, "The expired checkpoint remained on disk.");
            Expect(!string.Equals(filename, store.Target(path, @"\\replacement\share"), StringComparison.OrdinalIgnoreCase),
                "An equivalent drive letter could reuse a checkpoint from a different target.");
        }
        finally
        {
            ShowHome();
            if (pendingCheckpoints.Count > 0) await Task.WhenAll(pendingCheckpoints.Values.ToArray());
            store.Remove(filename);
            resumePrompt = null;
            checkpointStore = originalStore;
            runScan = savedRunner;
            settings.PendingScanRoot = originalRoot;
            settings.LastFolder = originalFolder;
            settings.LastSnapshot = originalSnapshot;
            settings.LastLocationStopped = originalStopped;
            settings.RecentPaths = recent;
            RecentList.ItemsSource = recent.ToArray();
        }
    }

    private static async Task CheckCloseSavesScanAsync(string path, string filename, ScanCheckpointStore store)
    {
        var window = new MainWindow(renderCheck: true) { checkpointStore = store };
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        int branches = 0;
        window.runScan = (engine, requested, _, token) => Task.Run(async () =>
        {
            engine.BeforeDirectoryRead = (node, stop) =>
            {
                if (node.Parent is null || ++branches != 2) return;
                paused.TrySetResult();
                stop.WaitHandle.WaitOne();
                stop.ThrowIfCancellationRequested();
            };
            return await engine.ScanAsync(requested, 1, token);
        });
        var scan = window.ScanPathAsync(path);
        try { await paused.Task.WaitAsync(TimeSpan.FromSeconds(8)); }
        finally { window.Close(); }
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(12));
        await scan;
        Expect(store.Load(filename, path, default) is { Cancelled: true } result && result.Root.FileCount == 1,
            "The window closed before its interrupted scan was written.");
    }
}
