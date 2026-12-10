using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Canopy.Core;

public static class Volumes
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceExW(string path, out ulong available, out ulong total, out ulong free);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDriveTypeW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
    internal static readonly DriveProbes Details = new(Read, TimeSpan.FromSeconds(2.5));
    public static string[] Roots() => Directory.GetLogicalDrives();
    public static string BasicKind(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? "Мережа" :
        GetDriveTypeW(Path.GetPathRoot(path) ?? path) switch { 2 => "USB / знімний", 4 => "Мережа", 5 => "Оптичний", 6 => "RAM", _ => "Локальний" };
    public static string Kind(string path)
    {
        var root = Path.GetPathRoot(path);
        var basic = BasicKind(path);
        if (basic is not ("Локальний" or "USB / знімний") || root is null || root.StartsWith(@"\\")) return basic;
        using var h = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return basic;
        byte[] query = new byte[12], response = new byte[1024];
        int bus = DeviceIoControl(h, 0x002D1400, query, 12, response, 1024, out var count, IntPtr.Zero) && count >= 32
            ? BitConverter.ToInt32(response, 28) : 0;
        query[0] = 7;
        if (DeviceIoControl(h, 0x002D1400, query, 12, response, 1024, out count, IntPtr.Zero) && count >= 9)
            return bus == 7 ? (response[8] == 0 ? "USB SSD" : "USB HDD") : response[8] != 0 ? "HDD" : bus == 17 ? "NVMe SSD" : "SSD";
        return bus == 7 ? "USB" : basic;
    }
    public static VolumeInfo? Read(string path, CancellationToken token = default)
    {
        var space = ReadCapacity(path, token);
        if (space is null) return null;
        token.ThrowIfCancellationRequested();
        string label = "", format = "";
        try { var drive = new DriveInfo(space.Path); label = drive.VolumeLabel; format = drive.DriveFormat; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        token.ThrowIfCancellationRequested();
        return space with { Label = label, Format = format, Kind = Kind(path) };
    }

    internal static VolumeInfo? ReadCapacity(string path, CancellationToken token)
    {
        try
        {
            var root = Path.GetPathRoot(path) ?? path;
            // UNC directories require a final backslash, including a bare share
            // whose separator Paths.Normalize may have removed.
            string directory = path.StartsWith(@"\\", StringComparison.Ordinal) ? path.TrimEnd('\\') + "\\" : path;
            token.ThrowIfCancellationRequested();
            if (!GetDiskFreeSpaceExW(Paths.Extended(directory), out var available, out var total, out var free))
            {
                token.ThrowIfCancellationRequested();
                if (!GetDiskFreeSpaceExW(directory, out available, out total, out free)) return null;
            }
            return new VolumeInfo(root, "", "", "", checked((long)total), checked((long)free), checked((long)available));
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or OverflowException) { return null; }
    }
    public static ScanProfile Profile(string path) => ScanProfile.For(Kind(path), Environment.ProcessorCount);
    public static int SuggestedWorkers(string path) => Profile(path).Workers;
}
