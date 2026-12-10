using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task CheckRendererSelectionAsync()
    {
        bool originalUseGpu = settings.UseGpu, originalStopped = backgroundStopped, originalScanning = scanning;
        var runner = runScan;
        var scan = result;
        var folder = current;
        var selection = selected;
        try
        {
            runScan = (_, _, _, _) => throw new InvalidOperationException("Switching GPU/CPU started a scan.");
            Expect(new AppSettings().UseGpu && JsonSerializer.Deserialize<AppSettings>("{}")!.UseGpu,
                "GPU was not the default for new or existing settings.");
            settings.UseGpu = true; await ApplyAppearanceAsync();
            string preferredBackend = Map.RenderBackend;
            var geometry = Map.CurrentLayout;
            int revision = Map.RasterRevision;
            var dialog = new AppearanceWindow(settings);
            var choice = LogicalTreeHelper.FindLogicalNode(dialog, "MapRenderer") as ComboBox;
            Expect(choice is not null && choice.SelectedIndex == 0 && choice.Items.Count == 2,
                "The GPU/CPU selector did not reflect saved settings.");
            choice!.SelectedIndex = 1;
            Expect(settings.UseGpu && Map.RasterRevision == revision, "An unapplied renderer choice changed settings or the map.");
            dialog.ApplySettings(); await ApplyAppearanceAsync();
            Expect(!settings.UseGpu && Map.RenderBackend == "CPU" && Map.RasterRevision > revision,
                "Applying CPU did not replace the GPU frame.");
            Expect(ReferenceEquals(geometry, Map.CurrentLayout) && ReferenceEquals(scan, result) && current == folder && selected == selection,
                "Switching to CPU rebuilt geometry, changed selection or replaced scan data.");
            if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 })
            {
                settings.Save(); // The read-only UI harness suppresses normal window settings writes.
                Expect(!AppSettings.Load().UseGpu && new AppearanceWindow(AppSettings.Load()) is { } savedDialog &&
                    LogicalTreeHelper.FindLogicalNode(savedDialog, "MapRenderer") is ComboBox { SelectedIndex: 1 },
                    "The CPU choice did not persist across settings reload.");
            }
            revision = Map.RasterRevision; await ApplyAppearanceAsync();
            Expect(Map.RasterRevision == revision, "Applying an unchanged renderer invalidated the frame cache.");

            // Stopped and live previews must use existing data and keep their scan state.
            backgroundStopped = true;
            dialog = new AppearanceWindow(settings);
            choice = (ComboBox)LogicalTreeHelper.FindLogicalNode(dialog, "MapRenderer");
            choice.SelectedIndex = 0; dialog.ApplySettings(); await ApplyAppearanceAsync();
            Expect(settings.UseGpu && Map.RenderBackend == preferredBackend && backgroundStopped && !scanning &&
                ReferenceEquals(geometry, Map.CurrentLayout), "GPU could not be re-enabled on a stopped map without resuming work.");
            if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 })
            {
                settings.Save();
                Expect(AppSettings.Load().UseGpu, "The re-enabled GPU choice was not saved.");
            }
            backgroundStopped = false; scanning = true;
            settings.UseGpu = false; await ApplyAppearanceAsync();
            Expect(scanning && Map.RenderBackend == "CPU" && ReferenceEquals(scan, result) &&
                ReferenceEquals(geometry, Map.CurrentLayout) && current == folder && selected == selection,
                "CPU selection on a live preview restarted work or changed the map scope/geometry.");

            // A late GPU frame must not overwrite the latest CPU choice.
            settings.UseGpu = true;
            var earlier = Map.RedrawAsync(settings);
            settings.UseGpu = false;
            await Map.RedrawAsync(settings);
            try { await earlier; } catch (OperationCanceledException) { }
            Expect(Map.RenderBackend == "CPU" && ReferenceEquals(geometry, Map.CurrentLayout),
                "A superseded render overwrote the latest renderer choice.");
        }
        finally
        {
            scanning = originalScanning; backgroundStopped = originalStopped; settings.UseGpu = originalUseGpu; runScan = runner;
            await ApplyAppearanceAsync();
            if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 }) settings.Save();
        }
    }
}
