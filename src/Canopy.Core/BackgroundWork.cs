using System.Runtime.InteropServices;

namespace Canopy.Core;

public static class BackgroundWork
{
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
    public static int RenderWorkers => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    // This scope must stay on one synchronous worker thread, never across await.
    public sealed class Scope : IDisposable
    {
        private readonly bool changed = OperatingSystem.IsWindows() && SetThreadPriority(GetCurrentThread(), 0x00010000);
        public void Dispose() { if (changed) SetThreadPriority(GetCurrentThread(), 0x00020000); }
    }
    public static Scope Enter() => new();
}
