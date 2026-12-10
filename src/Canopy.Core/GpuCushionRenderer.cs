using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Canopy.Core;

internal static unsafe class GpuCushionRenderer
{
    private const int ToneWidth = 4096, MaxMaterials = 512, MaxTiles = 1_000_000;
    private static readonly object Gate = new();
    private static DeviceHandle? device;
    private static string? adapter, failure;
    private static bool requested = OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "CanopyGpuNative.dll"));

    internal static void Disable() => requested = false;

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct TileInstance(int left, int top, int right, int bottom, CushionSurface surface, uint material)
    {
        public readonly float Left = left, Top = top, Right = right, Bottom = bottom;
        public readonly float NormalX = (float)-(2 * surface.A * left + surface.C), NormalY = (float)-(2 * surface.B * top + surface.D);
        public readonly float StepX = (float)(-2 * surface.A), StepY = (float)(-2 * surface.B);
        public readonly uint ToneRow = material;
    }

    internal static CushionRaster? TryRender(MapLayout layout, int width, int height, uint[] colors, bool tileBorders,
        bool lightTheme, double shadowDetail, double localContrast, double gamma, CancellationToken token, out string backend,
        double brightness = CushionRenderer.DefaultBrightness)
    {
        backend = "CPU";
        if (!requested) return null;
        if (layout.Tiles.Count > MaxTiles) { backend = "CPU · GPU tile limit"; return null; }

        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            if (failure is not null) { backend = failure; return null; }
            try
            {
                if (device is null)
                {
                    Span<char> name = stackalloc char[128];
                    fixed (char* description = name)
                    {
                        CheckGpu(Create(out nint handle, description));
                        device = new DeviceHandle(handle);
                    }
                    int length = name.IndexOf('\0');
                    adapter = new string(name[..(length < 0 ? name.Length : length)]);
                }
                var materials = new Dictionary<uint, uint>();
                var toneTables = new List<int[]>();
                gamma = double.IsFinite(gamma) ? Math.Clamp(gamma, .5, 3) : CushionRenderer.DefaultGamma;
                foreach (uint color in colors)
                {
                    token.ThrowIfCancellationRequested();
                    if (materials.ContainsKey(color)) continue;
                    if (materials.Count == MaxMaterials) { backend = "CPU · GPU palette limit"; return null; }
                    materials.Add(color, (uint)toneTables.Count);
                    toneTables.Add(CushionRenderer.BuildTones(color, lightTheme, gamma, whiteHighlights: true, brightness));
                }

                var pixels = new int[checked(width * height)];
                var owners = new int[pixels.Length]; Array.Fill(owners, -1);
                int toneRows = Math.Max(1, toneTables.Count);
                var tones = new int[toneRows * ToneWidth];
                for (int row = 0; row < toneTables.Count; row++)
                    for (int i = 0; i < ToneWidth; i++) tones[row * ToneWidth + i] = unchecked((int)0xFF000000) | toneTables[row][i];

                var instances = ArrayPool<TileInstance>.Shared.Rent(Math.Max(1, layout.Tiles.Count));
                try
                {
                    int visible = 0;
                    for (int id = 0; id < layout.Tiles.Count; id++)
                    {
                        if ((id & 511) == 0) token.ThrowIfCancellationRequested();
                        var tile = layout.Tiles[id];
                        var (left, top, right, bottom) = CushionRenderer.PixelBounds(tile.Bounds, width, height);
                        if (right <= left || bottom <= top) continue;
                        for (int y = top; y < bottom; y++) Array.Fill(owners, id, y * width + left, right - left);
                        var surface = CushionRenderer.FileDetailSurface(tile, localContrast);
                        instances[id] = new TileInstance(left, top, right, bottom, surface, materials[colors[id]]);
                        visible++;
                    }
                    token.ThrowIfCancellationRequested();
                    fixed (TileInstance* tileData = instances)
                    fixed (int* ownerData = owners)
                    fixed (int* toneData = tones)
                    fixed (int* output = pixels)
                    {
                        uint background = lightTheme ? 0xFFEDF1F5u : 0xFF101822u;
                        CheckGpu(Render(device, width, height, tileData, layout.Tiles.Count, ownerData, toneData, toneRows,
                            (float)shadowDetail, background, output));
                    }
                    token.ThrowIfCancellationRequested();
                    if (tileBorders) CushionRenderer.DrawBorders(layout, pixels, owners, width, height, token);
                    backend = "GPU · " + adapter;
                    return new CushionRaster(width, height, pixels, owners, visible);
                }
                finally { ArrayPool<TileInstance>.Shared.Return(instances); }
            }
            catch (Exception ex) when (ex is ExternalException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                device?.Dispose(); device = null;
                backend = failure = $"CPU · Direct3D 11 (0x{ex.HResult:X8})";
                return null;
            }
        }
    }

    private static void CheckGpu(int result)
    {
        if (result < 0) throw new COMException("Direct3D 11 map renderer failed.", result);
    }

    private sealed class DeviceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal DeviceHandle(nint value) : base(true) => SetHandle(value);
        protected override bool ReleaseHandle() { Destroy(handle); return true; }
    }

    [DllImport("CanopyGpuNative", EntryPoint = "CanopyGpuCreate", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern int Create(out nint device, char* adapter);

    [DllImport("CanopyGpuNative", EntryPoint = "CanopyGpuDestroy", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern void Destroy(nint device);

    [DllImport("CanopyGpuNative", EntryPoint = "CanopyGpuRender", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern int Render(DeviceHandle device, int width, int height, TileInstance* instances, int count, int* owners, int* tones,
        int rows, float shadow, uint background, int* output);
}
