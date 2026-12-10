using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private long operationGeneration;
    private bool backgroundStopped;
    private Func<DiskScanner, string, int, CancellationToken, Task<ScanResult>> runScan =
        (engine, path, workers, token) => Task.Run(() => engine.ScanAsync(path, workers, token));

    private void CancelBackgroundWork()
    {
        // Invalidate before cancellation: even a driver that completes late cannot publish its result.
        operationGeneration++;
        backgroundStopped = true;
        QueueInterruptedScan();
        HideResumeNotice();
        CancelFolderRefresh();
        CancelVolumeWork();
        if (scanner is { } engine) RefreshIssues(engine.ReadIssues, engine.Progress.Errors);
        scanCts?.Cancel(); scanCts = null; scanner = null;
        viewCts?.Cancel();
        progressTimer.Stop(); filterTimer.Stop(); resizeTimer.Stop();
        Map.CancelPendingRender();
        ClearFolderViews(); Map.ClearNavigationCache();
        scanning = false; previewUpdating = false;
        SetScanningControls(false);
    }

    private void SetScanningControls(bool active)
    {
        ScanBanner.Visibility = Visibility.Visible;
        SetScanActivity(active);
        StopButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ScanButton.IsEnabled = !active && !fileOperation;
        RefreshFolderButton.IsEnabled = !active && !fileOperation && folderRefreshCts is null;
        WorkersCombo.IsEnabled = SearchBox.IsEnabled = MetricCombo.IsEnabled = FilterButton.IsEnabled = !active;
    }

    private void StopAllWork()
    {
        if (settings.LastFolder is { Length: > 0 } lastFolder) RememberLocation(lastFolder, stopped: true);
        bool wasScanning = scanning;
        CancelBackgroundWork();
        if (wasScanning)
        {
            liveView = null; liveViewGeneration++; history.Clear(); historyPosition = -1;
            result = null; current = null; viewIndex = null; SelectNode(null);
            SummaryWarning.Visibility = Visibility.Visible;
            LogicalHint.Text = UiText.T("Зупинено • показано лише прочитану частину");
            AllocatedHint.Text = UiText.T("Зупинено • показано лише прочитану частину");
        }
        RenderVolumeUsage();
        ViewMeta.Text = UiText.T("  •  зупинено");
        ScanProgressText.Text = UiText.T("Читання зупинене — показано частину даних.");
        StatusText.Text = UiText.T("Зупинено. Щоб продовжити, натисніть «Сканувати» або виберіть диск.");
    }
}
