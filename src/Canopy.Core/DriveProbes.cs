namespace Canopy.Core;

// A provider may keep a synchronous request alive after Windows receives cancellation.
// Keep that drive's slot until its worker returns, even if the UI deadline has expired.
internal sealed class DriveProbes(Func<string, CancellationToken, VolumeInfo?> read, TimeSpan timeout)
{
    private sealed class Probe
    {
        internal readonly CancellationTokenSource Deadline;
        internal readonly TaskCompletionSource<VolumeInfo?> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Waiters;
        internal bool HasDriveListReader;

        internal Probe(TimeSpan timeout)
        {
            Deadline = new(timeout);
            Deadline.Token.Register(() => Reply.TrySetResult(null));
        }
    }

    private readonly Dictionary<string, Probe> pending = new(StringComparer.OrdinalIgnoreCase);

    internal Task<VolumeInfo?> ReadAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (pending)
        {
            if (!pending.TryGetValue(path, out var probe))
            {
                probe = new Probe(timeout);
                pending.Add(path, probe);
                _ = Task.Run(() => Read(path, probe));
            }
            if (!token.CanBeCanceled)
            {
                probe.HasDriveListReader = true;
                return probe.Reply.Task;
            }
            probe.Waiters++;
            return WaitForReaderAsync(probe, token);
        }
    }

    private async Task<VolumeInfo?> WaitForReaderAsync(Probe probe, CancellationToken token)
    {
        try { return await probe.Reply.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            lock (pending)
            {
                if (--probe.Waiters == 0 && !probe.HasDriveListReader && !probe.Reply.Task.IsCompleted)
                    _ = probe.Deadline.CancelAsync();
            }
        }
    }

    private void Read(string path, Probe probe)
    {
        using var deadline = probe.Deadline;
        VolumeInfo? result = null;
        Exception? failure = null;
        try
        {
            using var background = BackgroundWork.Enter();
            using var io = new NativeIoCancellation(deadline.Token);
            result = read(path, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            lock (pending)
            {
                pending.Remove(path);
                if (deadline.IsCancellationRequested) probe.Reply.TrySetResult(null);
                else if (failure is not null) probe.Reply.TrySetException(failure);
                else probe.Reply.TrySetResult(result);
            }
        }
    }
}
