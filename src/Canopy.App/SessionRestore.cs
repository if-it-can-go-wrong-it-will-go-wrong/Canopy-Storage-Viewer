using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private string? loadedSnapshotPath;

    private void RememberLocation(string folder, bool stopped = false)
    {
        settings.LastFolder = folder; settings.LastSnapshot = loadedSnapshotPath;
        settings.LastLocationStopped = stopped; SaveSettings();
    }

    public async Task RestoreLastLocationAsync()
    {
        string? folder = settings.LastFolder ?? settings.RecentPaths.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(folder)) return;
        try { folder = Paths.Normalize(folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        { StatusText.Text = UiText.T("Не вдалося відновити останній шлях. Виберіть диск або папку."); return; }
        string? snapshot = settings.LastSnapshot;
        AddressBox.Text = folder;
        if (settings.LastLocationStopped)
        {
            // Stop remains stopped across restarts; only an explicit Scan starts reading again.
            backgroundStopped = true; loadedSnapshotPath = snapshot;
            HomePanel.Visibility = Visibility.Collapsed; MapEmpty.Visibility = Visibility.Visible;
            ViewHeading.Text = folder; ViewMeta.Text = UiText.T("  •  зупинено");
            EmptyTitle.Text = UiText.T("Останню папку відновлено");
            EmptyHint.Text = StatusText.Text = UiText.T("Зупинено. Щоб продовжити, натисніть «Сканувати» або виберіть диск.");
            return;
        }
        if (!string.IsNullOrWhiteSpace(snapshot))
        {
            long generation = operationGeneration + 1;
            var previousResult = result;
            await LoadSnapshotPathAsync(snapshot, quiet: true);
            if (closing || backgroundStopped || generation != operationGeneration || result?.FromSnapshot != true || ReferenceEquals(result, previousResult)) return;
            var node = DiskScanner.FindNode(result.Root, folder);
            while (node?.IsDeleted == true) node = node.Parent;
            if (node is { IsDirectory: true }) await NavigateAsync(node);
        }
        else if (settings.PendingScanRoot is { } scanRoot && Paths.IsWithin(folder, scanRoot))
            await ScanPathAsync(scanRoot, folder);
        else await ScanPathAsync(folder);
    }
}
