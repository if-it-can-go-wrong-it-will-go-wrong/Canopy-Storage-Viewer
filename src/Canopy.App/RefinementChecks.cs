using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckRefinementUiAsync(string png)
    {
        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is not { Length: > 0 } data) return;
        string fixture = Path.Combine(data, "refinement-fixture");
        foreach (string name in new[] { "A", "B", "C" })
        {
            var folder = Path.Combine(fixture, name); Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "file.bin"), new string('x', 8193));
        }
        var originalRunner = runScan; Task? scanTask = null; int ordinal = 0;
        DiskNode? firstDirectory = null;
        using var firstEntered = new ManualResetEventSlim(); using var secondEntered = new ManualResetEventSlim();
        using var firstRelease = new ManualResetEventSlim(); using var restRelease = new ManualResetEventSlim();
        try
        {
            runScan = (engine, path, _, token) =>
            {
                engine.BeforeRefinement = (directory, cancellation) =>
                {
                    // This check pauses file-allocation work. Directory-only identity batches can run first.
                    if (!directory.Children.Any(child => !child.IsDirectory && child.UnknownAllocationCount > 0)) return;
                    if (Interlocked.Increment(ref ordinal) == 1)
                    { firstDirectory = directory; firstEntered.Set(); firstRelease.Wait(cancellation); }
                    else { secondEntered.Set(); restRelease.Wait(cancellation); }
                };
                return Task.Run(() => engine.ScanAsync(path, 1, token));
            };
            scanTask = ScanPathAsync(fixture);
            Expect(await Task.Run(() => firstEntered.Wait(5000)), "UI fixture did not reach allocation refinement.");
            for (int i = 0; i < 500 && previewUpdating; i++) await Task.Delay(10);
            await ShowProgressAsync(force: true);
            Expect(scanner!.Progress.Refining && scanner.LiveRoot!.FileCount == 3 && Map.CurrentLayout.Tiles.Count == 3 &&
                AllocatedText.Text == "…", "Refinement did not expose a full logical map with explicit pending allocation.");
            var file = firstDirectory!.Children.Single(); SelectNode(file);
            Expect(DetailOther.Text.Contains(UiText.T("уточнюється…")) && ActionPanel.IsEnabled, "Pending file details or actions are incorrect.");
            LanguageCombo.SelectedIndex = 1; await languageChangeTask;
            Expect(ScanProgressText.Text.StartsWith("Map available") && DetailOther.Text.Contains("refining…"), "Refinement status or details were not translated into English.");
            LanguageCombo.SelectedIndex = 0; await languageChangeTask;
            RootVisual.UpdateLayout();
            SaveVisual(RootVisual, png + ".refinement.png", 1460, 940);
            int raster = Map.RasterRevision, reuses = Map.CompletedPreviewReuses;
            var geometry = Map.CurrentLayout;
            firstRelease.Set();
            Expect(await Task.Run(() => secondEntered.Wait(5000)), "UI fixture did not pause after one refined directory.");
            await ShowProgressAsync();
            Expect(file.UnknownAllocationCount == 0 && !DetailOther.Text.Contains(UiText.T("уточнюється…")) &&
                ReferenceEquals(geometry, Map.CurrentLayout) && Map.RasterRevision == raster,
                "Refinement failed to refresh selected details or rebuilt unchanged logical pixels.");
            restRelease.Set(); await scanTask.WaitAsync(TimeSpan.FromSeconds(10));
            Expect(result!.Root.UnknownAllocationCount == 0 && Map.CompletedPreviewReuses == reuses + 1 && Map.RasterRevision == raster &&
                ReferenceEquals(Map.Root, result.Root) && Map.CurrentLayout.Frames.All(f => f.Node == f.Node.Identity),
                "Scan completion rebuilt the finished preview or retained preview folder copies.");

            firstEntered.Reset(); firstRelease.Reset(); ordinal = 0;
            scanTask = ScanPathAsync(fixture);
            Expect(await Task.Run(() => firstEntered.Wait(5000)), "UI Stop fixture did not reach refinement.");
            Stop_Click(StopButton, new RoutedEventArgs());
            await scanTask.WaitAsync(TimeSpan.FromSeconds(5));
            raster = Map.RasterRevision; await ShowProgressAsync();
            Expect(!scanning && !progressTimer.IsEnabled && !ScanActivity.IsIndeterminate && backgroundStopped &&
                Map.RasterRevision == raster, "Stop left refinement or map updates running.");
        }
        finally
        {
            firstRelease.Set(); restRelease.Set(); StopAllWork();
            if (scanTask is not null) await scanTask.WaitAsync(TimeSpan.FromSeconds(10));
            runScan = originalRunner; ShowHome();
        }
    }
}
