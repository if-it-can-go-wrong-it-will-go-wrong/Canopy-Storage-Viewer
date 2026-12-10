using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private CancellationTokenSource? folderRefreshCts;

    private void CancelFolderRefresh()
    {
        if (folderRefreshCts is not { } pending) return;
        folderRefreshCts = null;
        pending.Cancel();
        FinishFolderRefresh();
    }

    private void FinishFolderRefresh()
    {
        SetScanningControls(false);
        ActionPanel.IsEnabled = selected is { IsDeleted: false } && !fileOperation && FileActionScan() is not null;
        if (result is not null) UpdateSummary();
    }

    private async Task RefreshCurrentFolderAsync()
    {
        if (scanning || fileOperation || folderRefreshCts is not null || current is not { IsDeleted: false, IsLink: false } folder || result is not { } previous) return;
        string path = folder.FullPath;
        if (folder.Parent is null || previous.FromSnapshot) { await ScanPathAsync(path); return; }

        using var cancel = new CancellationTokenSource();
        folderRefreshCts = cancel;
        var token = cancel.Token;
        viewCts?.Cancel();
        Map.CancelPendingRender();
        RefreshFolderButton.IsEnabled = ActionPanel.IsEnabled = false;
        StopButton.Visibility = Visibility.Visible;
        SetScanActivity(true);
        ScanProgressText.Text = UiText.T("Оновлюю відкриту папку…");
        try
        {
            int workers = new[] { 0, 1, 2, 4, 8, 16 }[Math.Max(0, WorkersCombo.SelectedIndex)];
            var fresh = await runScan(new DiskScanner(), path, workers, token);
            token.ThrowIfCancellationRequested();
            if (fresh.Cancelled || !fresh.Root.EnumerationFinished)
            {
                StatusText.Text = UiText.T("Не вдалося повністю оновити папку. Показано попередні дані.");
                return;
            }
            var update = await Task.Run(() =>
            {
                using var background = BackgroundWork.Enter();
                return new BranchRefresh(previous, folder, fresh, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (closing || !ReferenceEquals(current, folder) || !ReferenceEquals(result, previous)) return;

            result = update.Commit();
            for (int i = history.Count - 1; i >= 0; i--)
            {
                string oldPath = history[i].FullPath;
                if (!Paths.IsWithin(oldPath, path)) continue;
                if (DiskScanner.FindNode(update.Folder, oldPath) is { } updated) history[i] = updated;
                else { history.RemoveAt(i); if (i <= historyPosition) historyPosition--; }
            }
            viewIndex = null;
            ClearFolderViews(); Map.ClearNavigationCache();
            folderRefreshCts = null;
            FinishFolderRefresh();
            await NavigateAsync(update.Folder);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested && !closing) ShowError(ex); }
        finally
        {
            if (ReferenceEquals(folderRefreshCts, cancel))
            {
                folderRefreshCts = null;
                FinishFolderRefresh();
            }
        }
    }
}
