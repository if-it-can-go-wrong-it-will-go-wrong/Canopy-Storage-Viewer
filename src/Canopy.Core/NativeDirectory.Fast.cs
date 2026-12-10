using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Canopy.Core;

internal static partial class NativeDirectory
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct FindData
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, ModifiedLow, ModifiedHigh;
        public uint SizeHigh, SizeLow, ReparseTag, Reserved;
        public fixed char Name[260];
        public fixed char Alternate[14];
    }
    private sealed class FindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public FindHandle() : base(true) { }
        protected override bool ReleaseHandle() => FindClose(handle);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern unsafe FindHandle FindFirstFileExW(string pattern, int info, FindData* data, int search, IntPtr filter, int flags);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern unsafe bool FindNextFileW(FindHandle handle, FindData* data);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool FindClose(IntPtr handle);

    // Fast logical-size discovery. Unknown allocation/identity are explicit until refinement.
    internal static unsafe bool ReadFast(string path, Action<NativeEntry> add, CancellationToken token, int batchPauseMs = 0)
    {
        using var io = new NativeIoCancellation(token);
        string pattern = Paths.Extended(path).TrimEnd('\\') + "\\*";
        for (int flags = 2; ; flags = 0)
        {
            token.ThrowIfCancellationRequested();
            PauseBatch(token, batchPauseMs);
            FindData data;
            using var handle = FindFirstFileExW(pattern, 1, &data, 0, IntPtr.Zero, flags);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error(); token.ThrowIfCancellationRequested();
                if (error is 2 or 18) return true;
                if (error is 1 or 50 or 87 or 120) { if (flags != 0) continue; return false; }
                throw new Win32Exception(error);
            }
            int count = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int length = 0;
                while (length < 260 && data.Name[length] != '\0') length++;
                if (length == 260) throw new IOException("Некоректний запис каталогу.");
                if (length > 0 && !(data.Name[0] == '.' && (length == 1 || length == 2 && data.Name[1] == '.')))
                    add(new NativeEntry(new string(data.Name, 0, length), ((long)data.SizeHigh << 32) | data.SizeLow, 0,
                        (FileAttributes)data.Attributes, FileTime(((long)data.ModifiedHigh << 32) | data.ModifiedLow),
                        FileTime(((long)data.CreatedHigh << 32) | data.CreatedLow), data.ReparseTag, default, false));
                if (batchPauseMs > 0 && (++count & 127) == 0) PauseBatch(token, batchPauseMs);
                if (FindNextFileW(handle, &data)) continue;
                int error = Marshal.GetLastWin32Error(); token.ThrowIfCancellationRequested();
                if (error != 18) throw new Win32Exception(error);
                return true;
            }
        }
    }
}
