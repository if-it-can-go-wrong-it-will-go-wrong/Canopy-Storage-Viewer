using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private async Task<string> CheckInteractionAndLanguagesAsync(string png)
    {
        void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        var originalScan = result!; var originalIndex = viewIndex!;
        Require(TopBar.ActualHeight <= 44 && SummaryBar.ActualHeight <= 32 && AddressBox.ActualWidth >= 140,
            "Compact header is too tall or crowds the address bar.");
        int expectedFiles = originalScan.Root.Walk().Count(n => !n.IsDirectory && originalIndex.Weight(n) > 0);
        Require(Map.CurrentLayout.Tiles.Sum(t => t.GroupedFiles > 0 ? t.GroupedFiles : 1) <= originalIndex.Matches(originalScan.Root) &&
            Map.CurrentLayout.Tiles.Count == Map.PixelVisibleFiles && Map.CurrentLayout.Tiles.All(t => !t.IsGroup || t.GroupedFiles > 0),
            "Map storage does not match visible files and tiny-file groups.");
        int revision = Map.RasterRevision, visible = Map.PixelVisibleFiles;
        double layoutMs = Map.LastLayoutMilliseconds, rasterMs = Map.LastRasterMilliseconds;
        var random = new Random(621);
        var samples = new List<double>();
        string selectedPath = DetailPath.Text;
        for (int i = 0; i < 1000; i++)
        {
            var point = new Point(random.NextDouble() * Map.ActualWidth, random.NextDouble() * Map.ActualHeight);
            var watch = Stopwatch.StartNew();
            Map.HoverAt(point);
            RootVisual.UpdateLayout();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        Require(Map.RasterRevision == revision && DetailPath.Text == selectedPath, "Hover rebuilt the raster or changed selection.");
        Map.ClearHover();
        var box = Map.CurrentLayout.Tiles.First(t => t.Bounds.Width >= 4 && t.Bounds.Height >= 4).Bounds;
        var lastPoint = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
        var expectedHover = Map.HitNode(lastPoint);
        var hoverPresented = new TaskCompletionSource<DiskNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int hoverUpdates = 0;
        void CountHover(DiskNode? node)
        {
            hoverUpdates++;
            hoverPresented.TrySetResult(node);
        }
        Map.Hovered += CountHover;
        try
        {
            for (int i = 0; i < 1000; i++)
                Map.QueueHover(new Point(random.NextDouble() * Map.ActualWidth, random.NextDouble() * Map.ActualHeight));
            Map.QueueHover(lastPoint);
            Require(hoverUpdates == 0, "Mouse input updated the overlay before the coalesced frame.");
            var actualHover = await hoverPresented.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Require(expectedHover is not null && ReferenceEquals(actualHover, expectedHover) && hoverUpdates == 1 &&
                Map.RasterRevision == revision && DetailPath.Text == selectedPath, "Hover burst lost the latest position, rebuilt the map or changed selection.");
        }
        finally { Map.Hovered -= CountHover; }
        SaveVisual(Map, png + ".hover.png", (int)Map.ActualWidth, (int)Map.ActualHeight);
        Map.HoverAt(new Point(-1, -1));
        var languageWatch = Stopwatch.StartNew();
        LanguageCombo.SelectedIndex = 1;
        await languageChangeTask;
        RootVisual.UpdateLayout();
        double languageMs = languageWatch.Elapsed.TotalMilliseconds;
        Require(MapGuideHeading.Text == "MAP CONTROLS", "The map gesture guide did not switch to English.");
        Require(UiText.IsEnglish && Equals(ScanButton.Content, "Scan") && Equals(FilterButton.Content, "Filters"), "Language selector did not update primary controls.");
        Require(DetailOther.Text.Contains("Allocated:") && CapacityText.Text.StartsWith("of ") &&
            !LogicalHint.Text.Any(c => c >= '\u0400' && c <= '\u04ff'), "Dynamic details or summary stayed in Ukrainian.");
        Require(FilesGrid.Columns[0].Header.ToString() == "Name" && ((TextBlock)FolderContentsPane.Children[0]).Text == "Folder contents", "Table captions were not translated.");
        Require(ReferenceEquals(result, originalScan) && ReferenceEquals(viewIndex, originalIndex) && Map.RasterRevision == revision, "Language switch rescanned or rerendered the data.");
        Require(UiLocalization.Captions.Values.All(s => UiText.English.ContainsKey(s)), "A XAML caption has no English translation.");
        Require(((IEnumerable<LegendRow>)LegendList.ItemsSource).First().DisplayCategory == "Video", "Legend category stayed in Ukrainian.");
        SaveVisual(RootVisual, png + ".en.png", 1460, 940);
        var appearance = new AppearanceWindow(settings);
        appearance.Measure(new Size(590, 800)); appearance.Arrange(new Rect(0, 0, 590, 800));
        Require(appearance.Title == "Colors and appearance", "Appearance dialog was not translated.");
        Require(appearance.DeveloperTab.Header.ToString() == "Developer" &&
            LogicalTreeHelper.FindLogicalNode(appearance, "DeveloperOptions") is CheckBox { Content: "Developer options" } &&
            LogicalTreeHelper.FindLogicalNode(appearance, "ResetDeveloperSettings") is Button { Content: "Restore defaults" } &&
            LogicalTreeHelper.FindLogicalNode(appearance, "TileBrightness") is Slider brightnessSlider &&
            System.Windows.Automation.AutomationProperties.GetName(brightnessSlider) == "Overall tile brightness",
            "Developer controls or defaults reset were not translated.");
        var rendererChoice = LogicalTreeHelper.FindLogicalNode(appearance, "MapRenderer") as ComboBox;
        Require(rendererChoice is not null && rendererChoice.SelectedIndex == (settings.UseGpu ? 0 : 1) &&
            rendererChoice.Items.Cast<string>().SequenceEqual(new[] { "GPU — graphics card", "CPU — processor" }) &&
            System.Windows.Automation.AutomationProperties.GetName(rendererChoice) == "Map rendering",
            "GPU/CPU choice is missing, unlocalized or out of sync.");
        var contrastSlider = LogicalTreeHelper.FindLogicalNode(appearance, "LocalContrast") as Slider;
        var gammaSlider = LogicalTreeHelper.FindLogicalNode(appearance, "GradientGamma") as Slider;
        Require(gammaSlider is not null && Math.Abs(gammaSlider.Value - settings.Gamma) < .001 &&
            System.Windows.Automation.AutomationProperties.GetName(gammaSlider) == "Gradient gamma", "Gamma slider is missing, unlocalized or out of sync.");
        Require(contrastSlider is not null && Math.Abs(contrastSlider.Value - settings.LocalContrast * 100) < .001 &&
            System.Windows.Automation.AutomationProperties.GetName(contrastSlider) == "File detail", "File detail slider is missing, unlocalized or out of sync.");
        var filters = new FilterWindow(filter);
        Require(filters.Title == "Map filters", "Filter dialog was not translated.");
        // Persistence checks use only the explicitly isolated test settings directory.
        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 })
        {
            settings.Save();
            Require(AppSettings.Load().Language == "en", "English preference was not persisted.");
            Require(AppSettings.Load().LocalContrast == settings.LocalContrast, "Tile contrast preference was not persisted.");
            Require(AppSettings.Load().Gamma == settings.Gamma, "Gamma preference was not persisted.");
        }
        LanguageCombo.SelectedIndex = 0;
        await languageChangeTask;
        Require(MapGuideHeading.Text == "КЛІКИ НА КАРТІ", "The map gesture guide did not switch back to Ukrainian.");
        Require(!UiText.IsEnglish && Equals(ScanButton.Content, "Сканувати") && DetailOther.Text.StartsWith("Виділено:"), "Switching back to Ukrainian failed.");
        Require(Map.RasterRevision == revision && ReferenceEquals(result, originalScan), "Switching back rebuilt the scan.");
        await CheckAiActionAsync(png);
        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 }) settings.Save();
        var oldSort = settings.Sort;
        settings.Sort = oldSort == SortMode.Name ? SortMode.SizeAscending : SortMode.Name;
        await DrawMapAsync();
        Require(Map.RasterRevision > revision, "Changing sort order did not invalidate the cached map.");
        settings.Sort = oldSort; await DrawMapAsync();
        var oldLocalContrast = settings.LocalContrast;
        int beforeShadows = Map.RasterRevision;
        int beforeShadowFiles = Map.CurrentLayout.Tiles.Count;
        settings.LocalContrast = oldLocalContrast == 0 ? .5 : 0; await DrawMapAsync();
        Require(Map.RasterRevision > beforeShadows && Map.CurrentLayout.Tiles.Count == beforeShadowFiles, "Changing tile contrast did not redraw the map or changed its file count.");
        settings.LocalContrast = oldLocalContrast; await DrawMapAsync();
        var gammaLayout = Map.CurrentLayout;
        var oldGamma = settings.Gamma;
        int beforeGamma = Map.RasterRevision;
        settings.Gamma = oldGamma == 2 ? 1.5 : 2; await DrawMapAsync();
        Require(Map.RasterRevision > beforeGamma && ReferenceEquals(gammaLayout, Map.CurrentLayout) && ReferenceEquals(result, originalScan),
            "Changing gamma rescanned, rebuilt geometry or failed to invalidate the raster.");
        settings.Gamma = oldGamma; await DrawMapAsync();
        var legacyBorders = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"TileBorders\":true}")!;
        Require(!System.Text.Json.JsonSerializer.Serialize(legacyBorders).Contains("\"TileBorders\"") && legacyBorders.Brightness == 1,
            "Retired borders were restored or older settings did not receive standard brightness.");
        var previousSettings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"RenderingVersion\":2,\"CushionHeight\":0.7,\"CushionScale\":0.6,\"ShadowDetail\":1}")!;
        Require(previousSettings.Gamma == 2, "Older settings did not receive gamma 2.");
        Require(previousSettings.LocalContrast == CushionRenderer.DefaultLocalContrast && previousSettings.CushionHeight == .7 && previousSettings.CushionScale == .6, "Updating older settings lost the user's relief choices.");
        if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 })
        {
            string settingsPath = Path.Combine(AppSettings.DataDirectory, "settings.json");
            string saved = File.ReadAllText(settingsPath);
            try
            {
                File.WriteAllText(settingsPath, "{\"RenderingVersion\":3,\"LocalContrast\":0.4}");
                Require(AppSettings.Load().LocalContrast == CushionRenderer.DefaultLocalContrast, "Old default contrast was not upgraded.");
                File.WriteAllText(settingsPath, "{\"RenderingVersion\":4,\"LocalContrast\":0.65,\"Squarified\":true,\"Cushions\":false,\"Gamma\":2}");
                var upgraded = AppSettings.Load();
                Require(upgraded.LocalContrast == .5 && upgraded.RenderingVersion == 5 && upgraded.Gamma == 2,
                    "Upgrade did not preserve gamma and migrate the former default file detail.");
                upgraded.Save();
                string migrated = File.ReadAllText(settingsPath);
                Require(!migrated.Contains("\"Squarified\"") && !migrated.Contains("\"Cushions\""),
                    "Retired options were persisted again.");
                File.WriteAllText(settingsPath, "{\"RenderingVersion\":3,\"LocalContrast\":0.23}");
                Require(AppSettings.Load().LocalContrast == .23, "Customized contrast was overwritten.");
            }
            finally { File.WriteAllText(settingsPath, saved); }
        }
        return $"Full-depth file tiles: {expectedFiles}\nFiles with pixels at this scale: {visible}\nLayout ms: {layoutMs:0.000}\nRaster and preparation ms: {rasterMs:0.000}\nHover + UI layout, 1000 samples, median ms: {samples[500]:0.000}\nHover p95 ms: {samples[950]:0.000}\nHover max ms: {samples[^1]:0.000}\nHover burst: 1001 positions coalesced into {hoverUpdates} update at the latest position.\nLanguage switch + UI layout ms: {languageMs:0.000}\nHover raster cache, instant UA/EN controls, dialogs, persistence, unchanged scan and sorting invalidation: PASS\nFile detail and gamma sliders, settings compatibility, persistence and redraw: PASS\nAI button, sanitized disclosure, UA/EN click dispatch, snapshot and empty selection, browser launch arguments: PASS (no browser opened; no data transmitted)\n";
    }

    private async Task CheckAiActionAsync(string png)
    {
        void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        var originalNode = selected;
        var originalLaunch = openAiChat;
        bool originalSnapshot = result!.FromSnapshot;
        var dispatched = new List<Uri>();
        openAiChat = dispatched.Add; // Exercise the real click handler without opening a browser or transmitting data.
        try
        {
            SelectNode(null);
            Require(!AskAiButton.IsEnabled && AiDisclosure.Visibility == Visibility.Collapsed, "AI control enabled without a selection.");
            AskAi_Click(AskAiButton, new RoutedEventArgs());
            Require(dispatched.Count == 0, "Empty selection dispatched an AI question.");
            var folder = new DiskNode { Name = @"C:\Users\FixturePrivateName\AppData\Local\Temp", IsDirectory = true };
            var file = new DiskNode { Name = "pagefile.sys", Parent = folder };
            SelectNode(file);
            Require(AskAiButton.IsEnabled && Equals(AskAiButton.Content, "Спитай AI про це") && AiDisclosure.Text.Contains("pagefile.sys") &&
                !AiDisclosure.Text.Contains("FixturePrivateName"), "AI disclosure/caption is not localized or private.");
            AskAiButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(dispatched.Count == 1 && dispatched[0] == CurrentAiQuestion()!.Url &&
                Uri.UnescapeDataString(dispatched[0].Query).Contains("Українською"), "Ukrainian AI button dispatched wrong question.");
            RootVisual.UpdateLayout();
            SaveVisual(RootVisual, png + ".ai-uk.png", 1460, 940);
            LanguageCombo.SelectedIndex = 1; await languageChangeTask;
            Require(Equals(AskAiButton.Content, "Ask AI about this") && AskAiButton.ContextMenu.Items[0] is MenuItem { Header: "Copy question" }, "AI controls did not switch to English.");
            AskAiButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(dispatched.Count == 2 && Uri.UnescapeDataString(dispatched[1].Query).Contains("in English"), "AI click reused previous language.");
            var privateFile = new DiskNode { Name = "FixturePrivateName-medical-report.pdf", Parent = folder };
            result.FromSnapshot = true;
            SelectNode(privateFile);
            AskAiButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(AskAiButton.IsEnabled && dispatched.Count == 3 && !Uri.UnescapeDataString(dispatched[2].Query).Contains("FixturePrivateName") &&
                AiDisclosure.Text.Contains("username-medical-report.pdf") && AiDisclosure.Text.Contains("name and path"), "Snapshot AI request leaked filename or did not use current selection.");
            RootVisual.UpdateLayout();
            SaveVisual(RootVisual, png + ".ai-en.png", 1460, 940);
            foreach (var (id, executable, flag) in new[] { ("ChromeHTML", "chrome.exe", "--new-window"),
                ("MSEdgeHTM", "msedge.exe", "--new-window"), ("OperaStable", "launcher.exe", "--new-window"),
                ("FirefoxURL-fixture", "firefox.exe", "-new-window") })
            {
                var info = BrowserLaunch.ForRegisteredBrowser(dispatched[0], id, $"\"C:\\Program Files\\Browser\\{executable}\" --single-argument \"%1\"");
                Require(info is not null && info.FileName == $"C:\\Program Files\\Browser\\{executable}" && !info.UseShellExecute &&
                    info.ArgumentList.SequenceEqual(new[] { flag, dispatched[0].AbsoluteUri }), "Browser command did not preserve isolated URL argument/new window.");
            }
            Require(BrowserLaunch.ForRegisteredBrowser(dispatched[0], "UnknownBrowser", "anything.exe") is null, "Unknown browser must use Windows URL association.");
            var nativeInfo = BrowserLaunch.CreateStartInfo(dispatched[0]);
            Require(nativeInfo.UseShellExecute ? nativeInfo.FileName == dispatched[0].AbsoluteUri :
                nativeInfo.ArgumentList.Count == 2 && nativeInfo.ArgumentList[1] == dispatched[0].AbsoluteUri,
                "Default browser launch did not contain the sanitized URL.");
            bool rejected = false;
            try { BrowserLaunch.CreateStartInfo(new Uri("https://example.org/")); }
            catch (ArgumentException) { rejected = true; }
            Require(rejected, "AI browser launcher accepted a different website.");
        }
        finally
        {
            openAiChat = originalLaunch;
            result.FromSnapshot = originalSnapshot;
            LanguageCombo.SelectedIndex = 0; await languageChangeTask;
            SelectNode(originalNode);
        }
    }
}
