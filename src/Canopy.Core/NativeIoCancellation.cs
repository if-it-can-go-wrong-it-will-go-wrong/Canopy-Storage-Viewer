using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Canopy.Core;

// Scope must stay on the same synchronous worker thread; never keep it across an await.
internal sealed class NativeIoCancellation : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelSynchronousIo(SafeFileHandle thread);
    private readonly SafeFileHandle thread;
    private readonly CancellationTokenRegistration registration;
    internal NativeIoCancellation(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        thread = OpenThread(1, false, GetCurrentThreadId());
        registration = token.Register(() => { if (!thread.IsInvalid) CancelSynchronousIo(thread); });
    }
    public void Dispose() { registration.Dispose(); thread.Dispose(); }
}
