using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;

using Canopy.Core;

namespace Canopy.App;

internal static class ShellActions
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHObjectProperties(IntPtr owner, uint type, string path, string? page);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    public static string DownloadsPath()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr) == 0)
        { try { return Marshal.PtrToStringUni(ptr)!; } finally { Marshal.FreeCoTaskMem(ptr); } }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, ErrorDialog = true });
    public static void Reveal(string path) => Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = "/select,\"" + path + "\"", UseShellExecute = true });
    public static void Properties(IntPtr owner, string path)
    { if (!SHObjectProperties(owner, 2, path, null)) throw new IOException(UiText.T("Не вдалося відкрити властивості.")); }
    public static Task RecycleAsync(MutationTarget target)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                // Windows owns the operation and all prompts. Never silently accept a permanent-delete fallback.
                target.Revalidate();
                if (target.IsDirectory) FileSystem.DeleteDirectory(target.FullPath, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                else FileSystem.DeleteFile(target.FullPath, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                tcs.SetResult();
            }
            catch (Exception e) { tcs.SetException(e); }
        }) { IsBackground = true, Name = "Canopy shell operation" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return tcs.Task;
    }
}
