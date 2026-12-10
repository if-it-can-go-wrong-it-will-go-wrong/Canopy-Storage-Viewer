using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private enum ResumeChoice { Cancel, Continue, Restart }
    private sealed record CheckpointRun(string Filename, Task<ScanResult> Scan);
    private ScanCheckpointStore? checkpointStore;
    private CheckpointRun? checkpointRun;
    private readonly Dictionary<string, Task> pendingCheckpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> savedThisSession = new(StringComparer.OrdinalIgnoreCase);
    private Task? checkpointCleanup;
    private Func<string, ResumeChoice>? resumePrompt;
    private bool waitingToClose;
    private bool resumeNoticeShown;
    private readonly DispatcherTimer resumeNoticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    private void InitializeScanResume(bool renderCheck)
    {
        resumeNoticeTimer.Tick += (_, _) => HideResumeNotice();
        if (renderCheck) return;
        checkpointStore = new ScanCheckpointStore(Path.Combine(AppSettings.DataDirectory, "scan-checkpoints"));
        CleanExpiredCheckpoints();
    }

    private void CleanExpiredCheckpoints()
    {
        if (checkpointStore is { } store && (checkpointCleanup is null || checkpointCleanup.IsCompleted))
            checkpointCleanup = Task.Run(store.Cleanup);
    }

    private async Task<(string? Filename, ScanResult? State, bool Cancel)> PrepareResumeAsync(string path, CancellationToken token)
    {
        if (checkpointStore is not { } store) return (null, null, false);
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(TimeSpan.FromSeconds(3));
        var probeToken = probe.Token;
        string? identity;
        try
        {
            identity = await Task.Run(() => ScanCheckpointIdentity.Read(path, probeToken), probeToken).WaitAsync(probeToken);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            identity = null;
        }
        token.ThrowIfCancellationRequested();
        if (identity is null) return (null, null, false);

        string filename = store.Target(path, identity);
        if (pendingCheckpoints.TryGetValue(filename, out var pending))
        {
            ScanProgressText.Text = UiText.T("Зберігаю прогрес сканування…");
            await pending.WaitAsync(token);
            ScanProgressText.Text = UiText.T("Читання каталогів…");
        }
        var savedAt = await Task.Run(() => store.GetSavedAt(filename), token);
        token.ThrowIfCancellationRequested();
        if (savedAt is null) return (filename, null, false);

        if (!savedThisSession.TryGetValue(filename, out var sessionDate) || sessionDate != savedAt.Value)
        {
            var choice = resumePrompt?.Invoke(path) ?? AskToResume(path);
            token.ThrowIfCancellationRequested();
            if (choice == ResumeChoice.Cancel) return (null, null, true);
            if (choice == ResumeChoice.Restart)
            {
                await Task.Run(() => store.Remove(filename), token);
                savedThisSession.Remove(filename);
                return (filename, null, false);
            }
        }

        ScanProgressText.Text = UiText.T("Завантажую збережений прогрес…");
        var state = await Task.Run(() =>
        {
            using var background = BackgroundWork.Enter();
            return store.Load(filename, path, token);
        }, token);
        return (filename, state, false);
    }

    private ResumeChoice AskToResume(string path)
    {
        var dialog = new ResumeScanWindow(path) { Owner = this };
        return dialog.ShowDialog() == true
            ? dialog.ContinueScan ? ResumeChoice.Continue : ResumeChoice.Restart
            : ResumeChoice.Cancel;
    }

    private void QueueInterruptedScan()
    {
        if (checkpointRun is not { } run || checkpointStore is not { } store) return;
        checkpointRun = null;
        var save = SaveAsync();
        pendingCheckpoints[run.Filename] = save;
        _ = ForgetWhenDoneAsync(save);

        async Task SaveAsync()
        {
            try
            {
                // The caller cancels enumeration immediately. Only serialize a
                // quiescent tree so partially read folders can be retried safely.
                var result = await run.Scan.WaitAsync(TimeSpan.FromSeconds(6));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var saveToken = timeout.Token;
                var task = Task.Run(() =>
                {
                    using var background = BackgroundWork.Enter();
                    return store.Save(run.Filename, result, saveToken);
                }, saveToken);
                var savedAt = await task.WaitAsync(saveToken);
                if (savedAt is { } date) savedThisSession[run.Filename] = date;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* A failed save leaves the previous checkpoint intact. */ }
        }

        async Task ForgetWhenDoneAsync(Task save)
        {
            await save;
            if (pendingCheckpoints.GetValueOrDefault(run.Filename) == save) pendingCheckpoints.Remove(run.Filename);
        }
    }

    private void ShowResumeNotice(DiskScanner engine)
    {
        if (!engine.DidResume || resumeNoticeShown) return;
        resumeNoticeShown = true;
        ResumeNoticeText.Text = UiText.T("Продовжую сканування");
        ResumeNotice.Visibility = Visibility.Visible;
        resumeNoticeTimer.Start();
    }

    private void HideResumeNotice()
    {
        resumeNoticeTimer.Stop();
        ResumeNotice.Visibility = Visibility.Collapsed;
    }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (waitingToClose) { e.Cancel = true; return; }
        if (closing) return;
        if (fileOperation)
        {
            e.Cancel = true;
            StatusText.Text = UiText.T("Завершіть або скасуйте файлову операцію перед закриттям.");
            return;
        }

        closing = true;
        CancelBackgroundWork();
        cacheTimer.Stop();
        SaveSettings();
        var saves = pendingCheckpoints.Values.ToArray();
        if (saves.Length == 0) return;
        e.Cancel = true;
        waitingToClose = true;
        RootVisual.IsEnabled = false;
        ScanProgressText.Text = StatusText.Text = UiText.T("Зберігаю прогрес сканування…");
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        await Task.WhenAll(saves);
        waitingToClose = false;
        Close();
    }
}
