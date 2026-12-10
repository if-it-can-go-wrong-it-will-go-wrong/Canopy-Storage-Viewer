using System.ComponentModel;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Canopy.Core;

internal readonly record struct FileIdentity(ulong Low, ulong High);
internal readonly record struct NativeEntry(string Name, long Length, long Allocated, FileAttributes Attributes,
    DateTime ModifiedUtc, DateTime CreatedUtc, uint ReparseTag, FileIdentity Id, bool AllocationKnown);

internal static partial class NativeDirectory
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int info, IntPtr buffer, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelSynchronousIo(SafeFileHandle thread);

    private static DateTime FileTime(long value)
    {
        try { return DateTime.FromFileTimeUtc(value); } catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
    }

    // 64 KiB directory batches include names, timestamps, allocation and IDs in one call.
    // No file content is opened; no administrator privileges or raw volume access required.
    internal static unsafe bool Read(string path, Action<NativeEntry> add, CancellationToken token, int capacity = 65536, int batchPauseMs = 0)
    {
        token.ThrowIfCancellationRequested();
        using var thread = OpenThread(1, false, GetCurrentThreadId());
        using var registration = token.Register(() => { if (!thread.IsInvalid) CancelSynchronousIo(thread); });
        token.ThrowIfCancellationRequested();
        using var handle = CreateFileW(Paths.Extended(path), 1, 7, IntPtr.Zero, 3, 0x02000000 | 0x00100000, IntPtr.Zero);
        if (handle.IsInvalid) { token.ThrowIfCancellationRequested(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        capacity = Math.Clamp(capacity, 65536, 262144);
        var buffer = Marshal.AllocHGlobal(capacity);
        var first = true;
        var infoClass = 19;
        var nameOffset = 88;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                PauseBatch(token, batchPauseMs);
                if (!GetFileInformationByHandleEx(handle, infoClass, buffer, (uint)capacity))
                {
                    int error = Marshal.GetLastWin32Error();
                    token.ThrowIfCancellationRequested();
                    if (error == 18) return true;
                    if (first && capacity > 65536 && error is 1 or 50 or 87 or 120)
                    { capacity = 65536; continue; }
                    if (first && error is 1 or 50 or 87 or 120)
                    {
                        // FAT/exFAT and some SMB servers implement FILE_FULL_DIR_INFO but not 128-bit IDs.
                        if (infoClass == 19) { infoClass = 14; nameOffset = 68; continue; }
                        return false;
                    }
                    throw new Win32Exception(error);
                }
                first = false;
                int offset = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    byte* p = (byte*)buffer + offset;
                    var next = *(uint*)p;
                    var nameBytes = *(uint*)(p + 60);
                    if (offset + (long)nameOffset + nameBytes > capacity || nameBytes % 2 != 0) throw new IOException("Некоректна відповідь файлової системи.");
                    var name = new string((char*)(p + nameOffset), 0, checked((int)nameBytes / 2));
                    if (name is not "." and not "..")
                        add(new NativeEntry(name, Math.Max(0, *(long*)(p + 40)), Math.Max(0, *(long*)(p + 48)),
                            (FileAttributes)(*(uint*)(p + 56)), FileTime(*(long*)(p + 24)), FileTime(*(long*)(p + 8)),
                            infoClass == 19 ? *(uint*)(p + 68) : 0,
                            infoClass == 19 ? new FileIdentity(*(ulong*)(p + 72), *(ulong*)(p + 80)) : default, true));
                    if (next == 0) break;
                    if (next < nameOffset || offset + (long)next + nameOffset > capacity) throw new IOException("Некоректний запис каталогу.");
                    offset += (int)next;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void PauseBatch(CancellationToken token, int milliseconds)
    {
        if (milliseconds > 0 && token.WaitHandle.WaitOne(milliseconds)) token.ThrowIfCancellationRequested();
    }

    internal static void ReadFallback(string path, Action<NativeEntry> add, CancellationToken token, int batchPauseMs = 0)
    {
        using var io = new NativeIoCancellation(token);
        var entries = new FileSystemEnumerable<NativeEntry>(path, (ref FileSystemEntry e) =>
            new NativeEntry(e.FileName.ToString(), e.IsDirectory ? 0 : e.Length, 0, e.Attributes,
                e.LastWriteTimeUtc.UtcDateTime, e.CreationTimeUtc.UtcDateTime, 0, default, false),
            new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, BufferSize = 65536 });
        int count = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if ((count++ & 127) == 0) PauseBatch(token, batchPauseMs);
            add(entry);
        }
    }
}
