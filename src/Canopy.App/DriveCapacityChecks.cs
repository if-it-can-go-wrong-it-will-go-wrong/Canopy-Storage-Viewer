using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckDriveCapacityColorsAsync(string png)
    {
        var saved = drives.ToArray(); string? theme = settings.Theme;
        try
        {
            drives.Clear();
            foreach (var (path, free) in new[] { (@"C:\", 50L), (@"D:\", 15L), (@"E:\", 3L) })
            {
                var row = new DriveRow { Path = path };
                row.Set(new VolumeInfo(path, "Capacity fixture", "NTFS", "SSD", 100L * 1024 * 1024 * 1024, free * 1024 * 1024 * 1024, free * 1024 * 1024 * 1024));
                drives.Add(row);
            }
            foreach (var mode in new[] { "dark", "light" })
            {
                await ChangeThemeAsync(mode); RootVisual.UpdateLayout();
                Expect(ReferenceEquals(drives[0].UsageBrush, FindResource("Accent")) && ReferenceEquals(drives[1].UsageBrush, FindResource("UsageWarning")) &&
                    ReferenceEquals(drives[2].UsageBrush, FindResource("UsageCritical")), "Capacity colors were not applied for the current theme.");
                SaveVisual(DriveList, png + ".drive-colors-" + mode + ".png", (int)Math.Ceiling(DriveList.ActualWidth), (int)Math.Ceiling(DriveList.ActualHeight));
            }
            Expect(DriveCapacity.BrushKey(79.99) == "Accent" && DriveCapacity.BrushKey(80) == "UsageWarning" &&
                DriveCapacity.BrushKey(94.99) == "UsageWarning" && DriveCapacity.BrushKey(95) == "UsageCritical", "Capacity warning boundaries changed.");
        }
        finally { drives.Clear(); foreach (var row in saved) drives.Add(row); await ChangeThemeAsync(theme ?? "auto"); }
    }
}
