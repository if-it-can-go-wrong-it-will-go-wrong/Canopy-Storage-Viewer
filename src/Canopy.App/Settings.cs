using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using Canopy.Core;

namespace Canopy.App;

public sealed class AppSettings
{
    public double CushionHeight { get; set; } = 1;
    public double CushionScale { get; set; } = .75;
    public double LocalContrast { get; set; } = CushionRenderer.DefaultLocalContrast;
    public double Gamma { get; set; } = CushionRenderer.DefaultGamma;
    public double Brightness { get; set; } = CushionRenderer.DefaultBrightness;
    public bool DeveloperOptionsEnabled { get; set; }
    public bool ColorByType { get; set; } = true;
    public bool UseGpu { get; set; } = true;
    public int RenderingVersion { get; set; }
    public int CategoryPaletteVersion { get; set; }
    public string Language { get; set; } = "uk";
    public SortMode Sort { get; set; }
    public bool LightTheme { get; set; }
    public string? Theme { get; set; }
    public double WindowWidth { get; set; } = 1540;
    public double WindowHeight { get; set; } = 980;
    public bool Maximized { get; set; }
    public int WorkerChoice { get; set; }
    public List<string> RecentPaths { get; set; } = [];
    public string? LastFolder { get; set; }
    public string? PendingScanRoot { get; set; }
    public string? LastSnapshot { get; set; }
    public bool LastLocationStopped { get; set; }
    public Dictionary<string, string> ExtensionColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> CategoryColors { get; set; } = [];
    public static string DataDirectory => Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Canopy-GPU-Test");
    public static AppSettings Load()
    {
        try
        {
            var path = Path.Combine(DataDirectory, "settings.json");
            if (!File.Exists(path)) return new() { RenderingVersion = 5, CategoryPaletteVersion = 1, Theme = "auto" };
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new();
            settings.Theme = settings.Theme is null ? (settings.LightTheme ? "light" : "dark") :
                settings.Theme is "light" or "dark" or "auto" ? settings.Theme : "auto";
            if (settings.RenderingVersion < 2)
            { settings.CushionHeight = 1; settings.CushionScale = .75; settings.RenderingVersion = 2; }
            if (!double.IsFinite(settings.CushionHeight)) settings.CushionHeight = 1;
            if (!double.IsFinite(settings.CushionScale)) settings.CushionScale = .75;
            if (!double.IsFinite(settings.LocalContrast)) settings.LocalContrast = CushionRenderer.DefaultLocalContrast;
            settings.Gamma = double.IsFinite(settings.Gamma) ? Math.Clamp(settings.Gamma, .5, 3) : CushionRenderer.DefaultGamma;
            settings.Brightness = CushionRenderer.NormalizeBrightness(settings.Brightness);
            settings.CushionHeight = Math.Clamp(settings.CushionHeight, .05, 4);
            settings.CushionScale = Math.Clamp(settings.CushionScale, .1, 1);
            settings.LocalContrast = Math.Clamp(settings.LocalContrast, 0, 1);
            // Upgrade the old default while retaining deliberately customized contrast values.
            if (settings.RenderingVersion < 5 && (Math.Abs(settings.LocalContrast - .4) < .00001 || Math.Abs(settings.LocalContrast - .65) < .00001))
                settings.LocalContrast = CushionRenderer.DefaultLocalContrast;
            settings.RenderingVersion = 5; // File detail now scales only the depth-decayed leaf ridge.
            settings.Language = settings.Language == "en" ? "en" : "uk";
            if (!double.IsFinite(settings.WindowWidth)) settings.WindowWidth = 1540;
            if (!double.IsFinite(settings.WindowHeight)) settings.WindowHeight = 980;
            settings.WorkerChoice = Math.Clamp(settings.WorkerChoice, 0, 5);
            settings.RecentPaths = (settings.RecentPaths ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Take(6).ToList();
            settings.ExtensionColors = new(settings.ExtensionColors ?? [], StringComparer.OrdinalIgnoreCase);
            settings.CategoryColors ??= [];
            if (settings.CategoryPaletteVersion < 1)
            {
                // Replace saved former defaults once, while retaining custom category colors.
                if (string.Equals(settings.CategoryColors.GetValueOrDefault("Архіви"), "#E784A5", StringComparison.OrdinalIgnoreCase))
                    settings.CategoryColors["Архіви"] = FileKinds.Color("Архіви");
                if (string.Equals(settings.CategoryColors.GetValueOrDefault(SystemFiles.Category), "#FF8B62", StringComparison.OrdinalIgnoreCase))
                    settings.CategoryColors[SystemFiles.Category] = FileKinds.Color(SystemFiles.Category);
                settings.CategoryPaletteVersion = 1;
            }
            return settings;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new() { CategoryPaletteVersion = 1 }; }
    }
    public void Save()
    {
        Directory.CreateDirectory(DataDirectory);
        var path = Path.Combine(DataDirectory, "settings.json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
    }
    public void Remember(string path)
    {
        RecentPaths.RemoveAll(x => Paths.Equal(x, path)); RecentPaths.Insert(0, path);
        if (RecentPaths.Count > 6) RecentPaths.RemoveRange(6, RecentPaths.Count - 6);
    }
}

public sealed class DriveRow : INotifyPropertyChanged
{
    private VolumeInfo? volume;
    internal VolumeInfo? Volume => volume;
    public required string Path { get; init; }
    public string Label { get; private set; } = UiText.T("Отримую дані…");
    public string Kind { get; set; } = "";
    public string DisplayKind => UiText.T(Kind);
    public string FreeLabel { get; private set; } = UiText.T("Перевірка доступності");
    public double UsedPercent { get; private set; }
    public Brush UsageBrush => (Brush)System.Windows.Application.Current.FindResource(DriveCapacity.BrushKey(UsedPercent));
    public string Tooltip { get; private set; } = "";
    public string TotalLabel { get; private set; } = "";
    public string UsedLabel { get; private set; } = "";
    public void Set(VolumeInfo? v)
    {
        volume = v;
        if (v is null) { Label = UiText.T("Немає відповіді"); FreeLabel = UiText.T("Натисніть, щоб спробувати"); Tooltip = Path; UsedPercent = 0; UsedLabel = TotalLabel = ""; }
        else
        {
            Label = v.Label.Length == 0 ? v.Format : v.Label; Kind = v.Kind; UsedPercent = v.UsedPercent;
            FreeLabel = Display.Bytes(v.FreeBytes) + UiText.T(" вільно");
            TotalLabel = UiText.T("із ") + Display.Bytes(v.TotalBytes);
            UsedLabel = UiText.T("Зайнято ") + Display.Bytes(v.UsedBytes) + $" • {v.UsedPercent:0.0}%";
            Tooltip = UiText.F("{0} {1}\n{2} • {3}\nВсього: {4}\nВільно: {5}", Path, Label, DisplayKind, v.Format, Display.Bytes(v.TotalBytes), Display.Bytes(v.FreeBytes));
            if (v.TotalBytes > 0) Tooltip += UiText.F("\nЗайнято: {0:0.0}%\n", v.UsedPercent) + UiText.T(DriveCapacity.Message(v.UsedPercent));
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    public void RefreshLanguage() => Set(volume);
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class FileRow(DiskNode node, ViewIndex index, long total) : INotifyPropertyChanged
{
    // WPF uses weak notifications instead of retaining the scan through PropertyDescriptor.
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public DiskNode Node { get; } = node;
    public string Name => Node.Name + (Node.IsDeleted ? UiText.T(" • видалено") : "");
    public string DisplayName => (Node.IsDeleted ? "×  " : Node.IsDirectory ? "▸  " : "    ") + Name + (Node.IsLink ? "  ↗" : "") + (Node.Issue is not null && !Node.IsLink ? "  !" : "");
    public long Bytes => index.Weight(Node);
    public string Size => Display.Bytes(Bytes);
    public string Share => total > 0 ? (Bytes * 100d / total).ToString("0.0", Display.Culture) + "%" : "—";
    public long FileCount => Node.FileCount;
    public string Count => Display.Count(FileCount);
    public DateTime ModifiedUtc => Node.ModifiedUtc;
    public string Modified => Node.ModifiedUtc == DateTime.MinValue ? "—" : Node.ModifiedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string Directory => Node.Parent?.FullPath ?? "";
}
public sealed record LegendRow(string Category, long Bytes, Brush Brush)
{
    public string DisplayCategory => UiText.T(Category);
    public string Size => Bytes > 0 ? Display.Bytes(Bytes) : "—";
}
