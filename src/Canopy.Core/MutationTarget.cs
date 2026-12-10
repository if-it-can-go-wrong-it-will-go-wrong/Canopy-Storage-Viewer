using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Canopy.Core;

internal sealed class MutationTarget
{
    private readonly DiskNode node;
    private readonly ScanResult scan;
    private readonly MutationStamp confirmed;
    internal string FullPath { get; }
    internal bool IsDirectory => node.IsDirectory;

    private MutationTarget(DiskNode node, ScanResult scan, string path, MutationStamp confirmed)
    {
        this.node = node;
        this.scan = scan;
        FullPath = path;
        this.confirmed = confirmed;
    }

    internal static MutationTarget Capture(DiskNode node, ScanResult scan)
    {
        var path = Paths.MutationPath(node, scan);
        using var handle = NativeDirectory.OpenItem(path, forRename: false);
        var stamp = NativeDirectory.ReadStamp(handle);
        stamp.CheckScan(node.Identity);
        return new(node, scan, path, stamp);
    }

    internal void Revalidate()
    {
        using var handle = OpenConfirmed(forRename: false);
    }

    internal void Rename(string name)
    {
        if (!Paths.IsSafeName(name) || name.EndsWith('.') || name.EndsWith(' ')) throw new ArgumentException(nameof(name));
        using var handle = OpenConfirmed(forRename: true);
        NativeDirectory.RenameHandle(handle, Path.Combine(Path.GetDirectoryName(FullPath)!, name));
    }

    private SafeFileHandle OpenConfirmed(bool forRename)
    {
        if (!Paths.Equal(FullPath, Paths.MutationPath(node, scan))) throw MutationStamp.Changed();
        var handle = NativeDirectory.OpenItem(FullPath, forRename);
        try
        {
            var current = NativeDirectory.ReadStamp(handle);
            current.CheckScan(node.Identity);
            if (current != confirmed) throw MutationStamp.Changed();
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }
}

internal readonly record struct MutationStamp(ulong Volume, FileIdentity Id, FileAttributes Type,
    DateTime CreatedUtc, DateTime ModifiedUtc, long Length)
{
    internal const FileAttributes TypeMask = FileAttributes.Directory | FileAttributes.ReparsePoint;
    internal static IOException Changed() => new("Об’єкт змінився після сканування. Оновіть папку й виберіть його ще раз.");

    internal void CheckScan(DiskNode node)
    {
        if ((node.Attributes & TypeMask) != Type || node.CreatedUtc != CreatedUtc || node.ModifiedUtc != ModifiedUtc ||
            (!node.IsDirectory && node.LogicalBytes != Length) || (node.IdentityOnDisk != default && node.IdentityOnDisk != Id))
            throw Changed();
    }
}

internal static partial class NativeDirectory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Modified;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedId { internal ulong Volume, Low, High; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, byte* buffer, uint size);

    internal static SafeFileHandle OpenItem(string path, bool forRename)
    {
        const uint readAttributes = 0x80, deleteAccess = 0x10000, openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        var handle = CreateFileW(Paths.Extended(path), readAttributes | (forRename ? deleteAccess : 0), 7,
            IntPtr.Zero, 3, openReparsePoint | backupSemantics, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error);
    }

    internal static unsafe MutationStamp ReadStamp(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        static long Combine(uint high, uint low) => ((long)high << 32) | low;
        static DateTime Time(System.Runtime.InteropServices.ComTypes.FILETIME time) =>
            FileTime(Combine((uint)time.dwHighDateTime, (uint)time.dwLowDateTime));
        ulong volume = info.Volume;
        var id = new FileIdentity((ulong)Combine(info.IndexHigh, info.IndexLow), 0);
        ExtendedId extended;
        if (GetFileInformationByHandleEx(handle, 18 /* FileIdInfo */, (IntPtr)(&extended), (uint)sizeof(ExtendedId)))
        {
            volume = extended.Volume;
            id = new(extended.Low, extended.High);
        }
        return new(volume, id, (FileAttributes)info.Attributes & MutationStamp.TypeMask,
            Time(info.Created), Time(info.Modified), Combine(info.SizeHigh, info.SizeLow));
    }

    internal static unsafe void RenameHandle(SafeFileHandle handle, string destination)
    {
        // FILE_RENAME_INFO has a pointer-aligned RootDirectory and an inline UTF-16 name.
        // Zero flags preserve the existing no-overwrite behavior.
        int lengthOffset = 2 * IntPtr.Size, nameOffset = lengthOffset + sizeof(uint);
        var buffer = new byte[checked(nameOffset + (destination.Length + 1) * sizeof(char) + IntPtr.Size)];
        BitConverter.TryWriteBytes(buffer.AsSpan(lengthOffset), destination.Length * sizeof(char));
        destination.AsSpan().CopyTo(MemoryMarshal.Cast<byte, char>(buffer.AsSpan(nameOffset)));
        fixed (byte* bytes = buffer)
            if (!SetFileInformationByHandle(handle, 3 /* FileRenameInfo */, bytes, (uint)buffer.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
