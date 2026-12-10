namespace Canopy.Core;

public sealed record ScanProfile(string Kind, int Workers, int BufferBytes)
{
    public bool IsNetwork => Kind == "Мережа";
    public static ScanProfile For(string kind, int processors)
    {
        int cpu = Math.Max(1, processors);
        int workers = kind switch
        {
            "HDD" or "USB HDD" or "Оптичний" => 1,
            "NVMe SSD" => Math.Clamp(cpu / 2, 2, 8),
            "SSD" or "RAM" => Math.Clamp(cpu / 2, 2, 8),
            "USB SSD" => Math.Clamp(cpu / 2, 2, 6),
            "Мережа" => 1,
            _ => 2
        };
        int buffer = kind is "SSD" or "NVMe SSD" or "RAM" ? 262144 : kind == "USB SSD" ? 131072 : 65536;
        return new(kind, workers, buffer);
    }
}
