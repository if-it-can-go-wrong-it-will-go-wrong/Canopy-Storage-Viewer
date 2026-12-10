namespace Canopy.Core;

public static class MemoryPolicy
{
    private const long MiB = 1024 * 1024;
    public static long AvailableBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes is > 0 and var bytes ? bytes : 4L * 1024 * MiB;
    // Leave room for the current map, transient work, Windows and other applications.
    public static long MetadataBudget(long available) => Math.Clamp(available / 8, 192 * MiB, 1024 * MiB);
    public static long MapCacheBudget => Math.Clamp(AvailableBytes / 256, 16 * MiB, 64 * MiB);
    public static long FolderCacheBudget => Math.Clamp(AvailableBytes / 1024, 4 * MiB, 16 * MiB);
}
