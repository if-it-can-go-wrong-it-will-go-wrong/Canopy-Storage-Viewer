using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private string? volumePath;
    private VolumeInfo? probedVolume, cachedVolume;
    private CancellationTokenSource? volumeReadCts, volumeCategoriesCts;
    private ScanResult? volumeCategoryScan;
    private Dictionary<string, long>? volumeCategoryBytes;
    private Task? volumeCategoriesTask;
    private Func<string, CancellationToken, VolumeInfo?> readVolumeCapacity = Volumes.ReadCapacity;
    private sealed record VolumeSegment(string Description, Brush Brush);

    private void ResetVolumeUsage()
    {
        volumePath = null;
        cachedVolume = probedVolume = null;
        volumeCategoryScan = null;
        volumeCategoryBytes = null;
        RenderVolumeUsage();
    }

    private void CancelVolumeWork()
    {
        var read = volumeReadCts;
        volumeReadCts = null;
        read?.Cancel();
        CancelVolumeCategories();
    }

    private void CancelVolumeCategories()
    {
        if (volumeCategoriesCts is not { } pending) return;
        volumeCategoriesCts = null;
        volumeCategoryScan = null;
        pending.Cancel();
    }

    private async Task BeginVolumeRead(string path)
    {
        volumePath = path;
        probedVolume = null;
        cachedVolume = drives.FirstOrDefault(row => Paths.Equal(row.Path, path))?.Volume;
        volumeCategoryScan = null;
        volumeCategoryBytes = null;

        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        volumeReadCts = probe;
        RenderVolumeUsage();
        var read = readVolumeCapacity;
        var token = probe.Token;
        try
        {
            var task = Task.Run(() =>
            {
                using var background = BackgroundWork.Enter();
                using var io = new NativeIoCancellation(token);
                return read(path, token);
            }, token);
            var volume = await task.WaitAsync(token);
            if (ReferenceEquals(volumeReadCts, probe))
            {
                probedVolume = volume;
                if (result is { FromSnapshot: false } scanned) scanned.Volume ??= volume;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(volumeReadCts, probe))
            {
                volumeReadCts = null;
                UpdateVolumeUsage();
            }
        }
    }

    private void UpdateVolumeUsage()
    {
        if (result is { } scanned && !ReferenceEquals(scanned, volumeCategoryScan))
        {
            CancelVolumeCategories();
            volumeCategoryScan = scanned;
            volumeCategoryBytes = null;
            if ((scanned.Volume ?? probedVolume ?? cachedVolume) is { } volume && CanShowBreakdown(volume))
                volumeCategoriesTask = CollectVolumeCategoriesAsync(scanned);
            else
                volumeCategoryScan = null;
        }
        RenderVolumeUsage();
    }

    private async Task CollectVolumeCategoriesAsync(ScanResult scanned)
    {
        using var cancel = new CancellationTokenSource();
        volumeCategoriesCts = cancel;
        var token = cancel.Token;
        try
        {
            var totals = await Task.Run(() =>
            {
                using var background = BackgroundWork.Enter();
                var categories = new Dictionary<string, long>();
                foreach (var node in scanned.Root.Walk())
                {
                    token.ThrowIfCancellationRequested();
                    // Counts physical allocations once, including sparse files and
                    // files with multiple hard links. Unknown space stays neutral.
                    if (node.IsDirectory || node.IsLink || node.IsDuplicateLink ||
                        node.UnknownAllocationCount > 0 || node.AllocatedBytes <= 0) continue;
                    string category = FileKinds.Category(node);
                    long currentTotal = categories.GetValueOrDefault(category);
                    categories[category] = currentTotal + Math.Min(long.MaxValue - currentTotal, node.AllocatedBytes);
                }
                return categories;
            }, token);
            if (ReferenceEquals(volumeCategoriesCts, cancel) && ReferenceEquals(result, scanned))
            {
                volumeCategoryBytes = totals;
                RenderVolumeUsage();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(volumeCategoriesCts, cancel)) volumeCategoriesCts = null;
        }
    }

    private static bool CanShowBreakdown(VolumeInfo volume) =>
        volume.TotalBytes > 0 && volume.FreeBytes >= 0 && volume.FreeBytes <= volume.TotalBytes;

    private void RenderVolumeUsage()
    {
        var volume = result?.Volume ?? probedVolume ?? cachedVolume;
        CapacityBreakdown.ItemsSource = null;
        CapacityScope.Visibility = Visibility.Collapsed;
        VolumePercent.Text = "";
        SummaryVolumeBar.Visibility = VolumeBar.Visibility = Visibility.Collapsed;
        if (volume is null)
        {
            bool home = volumePath is null && result is null;
            bool pending = volumeReadCts is not null;
            FreeText.Text = home ? "—" : pending ? "…" : UiText.T("Недоступно");
            CapacityText.Text = VolumeCaption.Text = home ? UiText.T("Оберіть накопичувач для аналізу.") :
                pending ? UiText.T("Отримую відомості про том") : UiText.T("Відомості про місткість тому недоступні.");
            return;
        }

        FreeText.Text = Display.Bytes(volume.FreeBytes);
        CapacityText.Text = UiText.T("із ") + Display.Bytes(volume.TotalBytes);
        if (volume.Kind.Length > 0) CapacityText.Text += " • " + UiText.T(volume.Kind);
        string note = "";
        if (result?.FromSnapshot == true)
            note = UiText.T("Стан на момент збереження.");
        else if (result?.HasDeletedItems == true)
            note = UiText.T("Вільне місце показано на момент сканування. Натисніть «Сканувати», щоб оновити.");
        else if (result?.Volume is null && probedVolume is null)
            note = UiText.T("Останні доступні відомості про том.");
        if (note.Length > 0) note = "\n" + note;
        if (!CanShowBreakdown(volume))
        {
            VolumeCaption.Text = UiText.F("Вільно {0} • Доступно вам {1}", Display.Bytes(volume.FreeBytes), Display.Bytes(volume.AvailableBytes)) + note;
            CapacityText.Text = VolumeCaption.Text;
            return;
        }

        VolumePercent.Text = UiText.F("{0:0.#}% зайнято", volume.UsedPercent);
        VolumeCaption.Text = UiText.F("Зайнято {0} ({1:0.0}%)\nВільно {2}\nДоступно вам {3}", Display.Bytes(volume.UsedBytes),
            volume.UsedPercent, Display.Bytes(volume.FreeBytes), Display.Bytes(volume.AvailableBytes)) + note;
        CapacityText.Text += "\n" + VolumeCaption.Text;

        var segments = new List<VolumeSegment>();
        var fill = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        long offset = 0;
        void Add(string name, long bytes, Color color)
        {
            if (bytes <= 0) return;
            fill.GradientStops.Add(new GradientStop(color, offset / (double)volume.TotalBytes));
            offset += bytes;
            fill.GradientStops.Add(new GradientStop(color, offset / (double)volume.TotalBytes));
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            segments.Add(new VolumeSegment(UiText.F("{0} · {1} ({2:0.#}%)", UiText.T(name), Display.Bytes(bytes),
                bytes * 100d / volume.TotalBytes), brush));
        }

        var totals = ReferenceEquals(volumeCategoryScan, result) ? volumeCategoryBytes : null;
        long remaining = volume.UsedBytes;
        if (totals is { Count: > 0 } && totals.Values.Sum(bytes => (decimal)bytes) <= remaining)
        {
            foreach (var group in FileKinds.Groups)
            {
                long bytes = totals.GetValueOrDefault(group.Key);
                if (bytes == 0) continue;
                var color = (Color)ColorConverter.ConvertFromString(settings.CategoryColors.GetValueOrDefault(group.Key) ?? group.Color);
                Add(group.Key, bytes, color);
                remaining -= bytes;
            }
            CapacityScope.Text = UiText.F("Категорії прочитаних файлів ({0}) за розміром на диску.", result!.Root.FullPath);
            CapacityScope.Visibility = Visibility.Visible;
        }
        else if (totals is { Count: > 0 })
        {
            CapacityScope.Text = UiText.T("Розподіл за категоріями недоступний: розмір прочитаних файлів перевищує зайняте місце, повідомлене томом.");
            CapacityScope.Visibility = Visibility.Visible;
        }
        var neutral = settings.LightTheme ? Color.FromRgb(112, 132, 155) : Color.FromRgb(92, 113, 140);
        Add(offset > 0 ? "Решта зайнятого місця" : "Зайнято", remaining, neutral);
        Add("Вільно", volume.FreeBytes, ((SolidColorBrush)FindResource("Stroke")).Color);
        fill.Freeze();
        SummaryVolumeBar.Fill = VolumeBar.Fill = fill;
        SummaryVolumeBar.Visibility = VolumeBar.Visibility = Visibility.Visible;
        AutomationProperties.SetName(SummaryVolumeBar, VolumeCaption.Text);
        CapacityBreakdown.ItemsSource = segments;
    }
}
