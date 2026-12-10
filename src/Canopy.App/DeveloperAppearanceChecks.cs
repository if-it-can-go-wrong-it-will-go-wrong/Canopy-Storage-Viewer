using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckDeveloperAppearanceAsync(string png)
    {
        var custom = new AppSettings { CushionHeight = 2, CushionScale = .4, Gamma = 2.5, LocalContrast = .8, Brightness = 1.4,
            UseGpu = false, ColorByType = false, Sort = SortMode.Name, ExtensionColors = new() { [".bin"] = "#123456" } };
        var dialog = new AppearanceWindow(custom);
        T Control<T>(string name) where T : FrameworkElement => (T)LogicalTreeHelper.FindLogicalNode(dialog, name);
        var tabs = Control<TabControl>("AppearanceTabs");
        var enabled = Control<CheckBox>("DeveloperOptions");
        var fields = Control<StackPanel>("DeveloperSettings");
        var reset = Control<Button>("ResetDeveloperSettings");
        var brightness = Control<Slider>("TileBrightness");
        Expect(tabs.Items.Count == 2 && tabs.SelectedIndex == 0 && !fields.IsEnabled && !reset.IsEnabled &&
            !Control<Slider>("GradientGamma").IsEnabled && Control<ComboBox>("MapRenderer").IsEnabled,
            "Developer settings were not isolated and locked while general settings remained available.");
        Capture("general");
        dialog.DeveloperTab.IsSelected = true; Capture("developer-locked");
        enabled.IsChecked = true;
        Expect(fields.IsEnabled && reset.IsEnabled && Control<Slider>("GradientGamma").IsEnabled,
            "Developer options did not unlock the advanced fields and reset action.");
        brightness.Value = 175; Control<TextBox>("CushionHeight").Text = "invalid";
        reset.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Expect(brightness.Value == 100 && Control<TextBox>("CushionHeight").Text == "1" &&
            Control<TextBox>("CushionScale").Text == "0.75" && Control<Slider>("GradientGamma").Value == 2 &&
            Control<Slider>("LocalContrast").Value == 50 && Control<TextBox>("ExtensionColors").Text == "" &&
            custom.Brightness == 1.4 && custom.ExtensionColors.Count == 1,
            "Reset did not restore the developer form defaults or changed settings before Apply.");
        Capture("developer-enabled");
        dialog.ApplySettings();
        Expect(custom.Brightness == 1 && custom.CushionHeight == 1 && custom.CushionScale == .75 && custom.Gamma == 2 &&
            custom.LocalContrast == .5 && custom.ExtensionColors.Count == 0 && custom.DeveloperOptionsEnabled &&
            FileKinds.Groups.All(g => custom.CategoryColors.GetValueOrDefault(g.Key) == g.Color) &&
            !custom.UseGpu && !custom.ColorByType && custom.Sort == SortMode.Name,
            "Apply did not commit reset defaults or reset general options too.");
        enabled.IsChecked = false;
        Expect(!fields.IsEnabled && !reset.IsEnabled, "Disabling developer options left fields editable.");
        dialog.ApplySettings();
        Expect(!custom.DeveloperOptionsEnabled && JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(custom)) is
            { DeveloperOptionsEnabled: false, Brightness: 1 }, "Developer lock and brightness did not survive serialization.");

        double previous = settings.Brightness;
        var geometry = Map.CurrentLayout; var scanned = result; var selection = selected;
        try
        {
            int revision = Map.RasterRevision;
            settings.Brightness = previous == .75 ? 1.25 : .75;
            await ApplyAppearanceAsync();
            Expect(Map.RasterRevision > revision && ReferenceEquals(geometry, Map.CurrentLayout) &&
                ReferenceEquals(scanned, result) && ReferenceEquals(selection, selected),
                "Brightness did not invalidate pixels, or changed geometry, scan data or selection.");
            if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 })
            {
                settings.Save(); Expect(AppSettings.Load().Brightness == settings.Brightness, "Brightness was not saved.");
            }
            if (Map.RenderBackend.StartsWith("GPU", StringComparison.Ordinal)) CheckGpuBrightness();
        }
        finally
        {
            settings.Brightness = previous; await ApplyAppearanceAsync();
            if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 }) settings.Save();
        }

        void Capture(string name)
        {
            var size = new Size(590, 500);
            dialog.DialogRoot.Measure(size); dialog.DialogRoot.Arrange(new Rect(size)); dialog.DialogRoot.UpdateLayout();
            SaveVisual(dialog.DialogRoot, png + $".{name}.png", 590, 500);
        }
    }
    private static void CheckGpuBrightness()
    {
        var node = new DiskNode { Name = "brightness.bin", LogicalBytes = 1, FileCount = 1 };
        var rect = new MapRect(0, 0, 96, 64);
        var layout = new MapLayout([new MapTile(node, rect, 1, false, 1, default(CushionSurface).AddRidge(rect, 1), 1)], []);
        uint[] palette = [0x8E9BB2];
        foreach (bool light in new[] { false, true })
            foreach (double brightness in new[] { .5, 1, 1.5 })
            {
                var gpu = GpuCushionRenderer.TryRender(layout, 96, 64, palette, false, light, CushionRenderer.FolderShadowDetail,
                    .5, 2, default, out string backend, brightness);
                var cpu = CushionRenderer.Render(layout, 96, 64, palette, true, default, shadowDetail: CushionRenderer.FolderShadowDetail,
                    lightTheme: light, gamma: 2, whiteHighlights: true, brightness: brightness);
                Expect(gpu is not null && backend.StartsWith("GPU", StringComparison.Ordinal) && gpu.TileAtPixel.SequenceEqual(cpu.TileAtPixel),
                    "GPU brightness failed or changed exact file hit targets.");
                foreach (int shift in new[] { 0, 8, 16 })
                    Expect(cpu.Pixels.Zip(gpu!.Pixels).All(p => Math.Abs(((p.First >> shift) & 255) - ((p.Second >> shift) & 255)) <= 1),
                        "CPU/GPU brightness differs beyond one channel rounding unit.");
            }
    }
}
