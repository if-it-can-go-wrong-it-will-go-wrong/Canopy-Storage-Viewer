using System.Windows;
using System.Windows.Media;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckVolumeUsageAsync(string png)
    {
        var savedRunner = runScan;
        var savedReader = capacityProbes;
        var previousFolder = settings.LastFolder;
        bool previousStopped = settings.LastLocationStopped;
        var recent = settings.RecentPaths.ToList();
        var volume = new VolumeInfo(@"C:\", "", "", "SSD", 100, 40, 35);
        const string path = @"C:\Canopy-capacity-fixture";
        var root = new DiskNode { Name = path, IsDirectory = true, EnumerationFinished = true, LogicalBytes = 70,
            AllocatedBytes = 35, FileCount = 4 };
        root.Children =
        [
            new() { Name = "video.mp4", Parent = root, LogicalBytes = 20, AllocatedBytes = 20, FileCount = 1 },
            new() { Name = "system.dll", Parent = root, Attributes = FileAttributes.System, LogicalBytes = 15, AllocatedBytes = 15, FileCount = 1 },
            new() { Name = "unread.txt", Parent = root, LogicalBytes = 30, UnknownAllocationCount = 1, FileCount = 1 },
            new() { Name = "link.mp4", Parent = root, LogicalBytes = 5, IsDuplicateLink = true, FileCount = 1 }
        ];
        var finishScan = new TaskCompletionSource<ScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            runScan = (_, _, _, token) => finishScan.Task.WaitAsync(token);
            capacityProbes = new((requested, _) => Paths.Equal(requested, path) ? volume : null, TimeSpan.FromSeconds(5));
            var scan = ScanPathAsync(path);
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (probedVolume is null && deadline.ElapsedMilliseconds < 3000)
                await Task.Delay(20);
            Expect(scanning && result is null && !scan.IsCompleted && FreeText.Text == Display.Bytes(40) &&
                SummaryVolumeBar.Visibility == Visibility.Visible, "Capacity did not appear before scan completion.");

            var finished = new ScanResult { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.FromSeconds(1) };
            finishScan.SetResult(finished);
            await scan;
            if (volumeCategoriesTask is not null) await volumeCategoriesTask;
            Expect(finished.Volume == volume && FreeText.Text == Display.Bytes(40) && VolumeCaption.Text.Contains(Display.Bytes(35)),
                "The early capacity result was lost, or available quota was confused with free space.");
            var stops = ((LinearGradientBrush)SummaryVolumeBar.Fill).GradientStops;
            Expect(stops.Count == 8 && stops[1].Offset == .20 && stops[3].Offset == .35 && stops[5].Offset == .60 &&
                stops[7].Offset == 1 && stops[0].Color == (Color)ColorConverter.ConvertFromString(settings.CategoryColors.GetValueOrDefault("Відео") ?? FileKinds.Color("Відео")) &&
                stops[2].Color == (Color)ColorConverter.ConvertFromString(settings.CategoryColors.GetValueOrDefault(SystemFiles.Category) ?? FileKinds.Color(SystemFiles.Category)),
                "The capacity segments did not match allocated file categories, other used or free space.");
            RootVisual.UpdateLayout();
            SaveVisual(RootVisual, png + ".volume-summary.png", 1460, 940);

            // Opening a snapshot with missing totals cannot reuse the previous disk's data.
            result = new ScanResult { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.Zero, FromSnapshot = true };
            ResetVolumeUsage();
            Expect(SummaryVolumeBar.Visibility == Visibility.Collapsed && FreeText.Text == UiText.T("Недоступно"),
                "A snapshot without volume data inherited live capacity from the previous drive.");
        }
        finally
        {
            finishScan.TrySetCanceled();
            runScan = savedRunner;
            capacityProbes = savedReader;
            settings.LastFolder = previousFolder;
            settings.LastLocationStopped = previousStopped;
            settings.RecentPaths = recent;
            RecentList.ItemsSource = recent.ToArray();
            ShowHome();
        }
    }
}
