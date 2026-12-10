using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Canopy.Core;

namespace Canopy.App;

internal sealed class ScanCheckpointStore(string directory)
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);
    private const long DiskBudget = 512L * 1024 * 1024;
    private const int CacheCount = 8;
    private readonly object diskGate = new();

    internal string Target(string path, string identity)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((path + "\n" + identity).ToUpperInvariant())));
        return Path.Combine(directory, hash + ".scanstate");
    }

    internal DateTime? GetSavedAt(string filename)
    {
        try
        {
            var file = new FileInfo(filename);
            if (!file.Exists) return null;
            if (Expired(file, DateTime.UtcNow) || file.Length > Snapshot.MaxCheckpointBytes)
            {
                Remove(filename);
                return null;
            }
            return file.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal ScanResult? Load(string filename, string path, CancellationToken token)
    {
        try
        {
            if (GetSavedAt(filename) is null) return null;
            var state = Snapshot.LoadCheckpoint(filename, token);
            if (!state.Root.EnumerationFinished || !Paths.Equal(state.Root.Name, path))
                throw new InvalidDataException("Invalid checkpoint root.");
            return state;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        {
            Remove(filename);
            return null;
        }
    }

    internal DateTime? Save(string filename, ScanResult result, CancellationToken token)
    {
        if (!result.Root.EnumerationFinished || result.MemoryLimited || result.Root.Children.Length == 0) return null;
        try
        {
            lock (diskGate)
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(directory);
                if (!Snapshot.SaveCheckpoint(result, filename, token)) return null;
                Cleanup();
                return GetSavedAt(filename);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal void Cleanup()
    {
        lock (diskGate)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                DateTime now = DateTime.UtcNow;
                var files = new DirectoryInfo(directory).EnumerateFiles("*.scanstate")
                    .OrderByDescending(file => file.LastWriteTimeUtc);
                long remaining = DiskBudget;
                int count = 0;
                foreach (var file in files)
                {
                    if (Expired(file, now) || file.Length > Snapshot.MaxCheckpointBytes || count >= CacheCount || file.Length > remaining)
                        Remove(file.FullName);
                    else
                    {
                        remaining -= file.Length;
                        count++;
                    }
                }
                foreach (var temp in new DirectoryInfo(directory).EnumerateFiles("*.scanstate.tmp-*"))
                    if (Expired(temp, now)) Remove(temp.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void Remove(string filename)
    {
        try { File.Delete(filename); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Expired(FileInfo file, DateTime now) =>
        file.LastWriteTimeUtc <= now - Lifetime || file.LastWriteTimeUtc > now;
}
