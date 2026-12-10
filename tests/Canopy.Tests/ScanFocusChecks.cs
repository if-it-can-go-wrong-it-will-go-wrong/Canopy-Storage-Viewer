using Canopy.Core;

internal static partial class Program
{
    private static async Task CheckScanFocusAsync(string workspace)
    {
        var hdd = ScanProfile.For("HDD", 16); var usbHdd = ScanProfile.For("USB HDD", 16);
        var nvme = ScanProfile.For("NVMe SSD", 16); var usbSsd = ScanProfile.For("USB SSD", 16); var network = ScanProfile.For("Мережа", 16);
        Check(hdd.Workers == 1 && usbHdd.Workers == 1 && usbSsd.Workers > 1 && nvme.Workers > usbSsd.Workers && network.IsNetwork && network.Workers == 1,
            "storage profiles distinguish rotating USB disks, SSDs, NVMe and network shares with bounded concurrency");
        Check(hdd.BufferBytes == 65536 && network.BufferBytes == 65536 && usbSsd.BufferBytes == 131072 && nvme.BufferBytes == 262144,
            "batched metadata buffers suit local fast devices and retain conservative network requests");
        Check(BackgroundWork.RenderWorkers is >= 1 and <= 4 && BackgroundWork.RenderWorkers <= Math.Max(1, Environment.ProcessorCount / 2),
            "map raster workers leave processor capacity for other programs");
        string fixture = Path.Combine(workspace, "focus-fixture"), focus = Path.Combine(fixture, "SteamLibrary");
        WriteFile(Path.Combine(focus, "steamapps", "common", "Game", "Data", "VirtualTextures", "textures.pak"), 100);
        WriteFile(Path.Combine(fixture, "Other", "outer.bin"), 50);
        var scanner = new DiskScanner(); scanner.FocusOnPath(focus);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pending = scanner.ScanAsync(fixture, 4, cancel.Token);
        for (int i = 0; i < 500 && !scanner.FocusedScopeFinished && !pending.IsCompleted; i++) await Task.Delay(10);
        Check(scanner.FocusedScopeFinished && !pending.IsCompleted && scanner.LiveRoot!.FileCount == 1,
            "focused scanning finishes the selected subtree while preserving pending outer branches");
        var read = DiskScanner.FindNode(scanner.LiveRoot!, Path.Combine(focus, "steamapps", "common", "Game", "Data", "VirtualTextures", "textures.pak"));
        scanner.FocusOnPath(fixture);
        var finished = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Check(finished.Root.FileCount == 2 && finished.NativeDirectoryCount == finished.Root.DirectoryCount + 1 &&
            ReferenceEquals(read, DiskScanner.FindNode(finished.Root, read!.FullPath)), "resuming the root retains the same discovered file and enumerates each directory exactly once");
        scanner = new DiskScanner(); scanner.FocusOnPath(focus);
        using var stop = new CancellationTokenSource(); pending = scanner.ScanAsync(fixture, 2, stop.Token);
        for (int i = 0; i < 500 && !scanner.FocusedScopeFinished; i++) await Task.Delay(10);
        stop.Cancel();
        var stopped = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Check(stopped.Cancelled && stopped.Root.FileCount == 1, "Stop cancels scanning even when all outer branches are deferred");
    }
}
