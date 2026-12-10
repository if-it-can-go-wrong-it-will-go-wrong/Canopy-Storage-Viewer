using System.Runtime.InteropServices;
using System.Text;

namespace Canopy.Core;

internal static class ScanCheckpointIdentity
{
    [DllImport("mpr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WNetGetConnectionW(string local, StringBuilder remote, ref int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder mount, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mount, StringBuilder volume, int length);

    internal static string? Read(string path, CancellationToken token)
    {
        using var io = new NativeIoCancellation(token);
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return Path.GetPathRoot(path);

        string? root = Path.GetPathRoot(path);
        if (root is null) return null;
        if (Volumes.BasicKind(path) == "Мережа")
        {
            var share = new StringBuilder(2048);
            int length = share.Capacity;
            return WNetGetConnectionW(root.TrimEnd('\\'), share, ref length) == 0 ? share.ToString() : null;
        }

        var mount = new StringBuilder(32768);
        var volume = new StringBuilder(64);
        if (!GetVolumePathNameW(Paths.Extended(path), mount, mount.Capacity) &&
            !GetVolumePathNameW(path, mount, mount.Capacity)) return null;
        token.ThrowIfCancellationRequested();
        return GetVolumeNameForVolumeMountPointW(mount.ToString(), volume, volume.Capacity) ? volume.ToString() : null;
    }
}
