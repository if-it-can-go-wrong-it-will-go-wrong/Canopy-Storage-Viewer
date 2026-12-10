using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private static void Expect(bool value, string error) { if (!value) throw new InvalidOperationException(error); }
    private async Task CheckStopAndSwitchAsync()
    {
        var originalRunner = runScan;
        var recent = settings.RecentPaths.ToList();
        var first = new TaskCompletionSource<ScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new List<CancellationToken>();
        int calls = 0;
        static ScanResult Fake(string path)
        {
            var root = new DiskNode { Name = path, IsDirectory = true, LogicalBytes = 100, AllocatedBytes = 100, FileCount = 1, EnumerationFinished = true };
            root.Children = [new() { Name = "fixture.bin", Parent = root, LogicalBytes = 100, AllocatedBytes = 100, FileCount = 1, EnumerationFinished = true }];
            return new() { Root = root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.FromMilliseconds(1) };
        }
        try
        {
            runScan = (_, _, _, token) => { tokens.Add(token); return ++calls == 1 ? first.Task : second.Task; };
            var a = ScanPathAsync(@"C:\Canopy-cancel-fixture");
            Expect(scanning && AddressBox.Text.StartsWith("C:"), "First synthetic scan did not start.");
            var b = ScanPathAsync(@"G:\Canopy-cancel-fixture");
            Expect(tokens[0].IsCancellationRequested && scanning && AddressBox.Text.StartsWith("G:"), "Switching drives did not cancel the old scan.");
            Stop_Click(StopButton, new RoutedEventArgs());
            Expect(tokens[1].IsCancellationRequested && !scanning && backgroundStopped && ScanButton.IsEnabled && !progressTimer.IsEnabled,
                "Stop did not immediately cancel and unlock the interface.");
            first.SetResult(Fake(@"C:\Canopy-cancel-fixture")); second.SetResult(Fake(@"G:\Canopy-cancel-fixture"));
            await Task.WhenAll(a, b);
            int revision = Map.RasterRevision;
            await ShowProgressAsync(); await RefreshViewAsync(); await DrawMapAsync();
            Expect(calls == 2 && backgroundStopped && !scanning && result is null && current is null &&
                AddressBox.Text.StartsWith("G:") && Map.RasterRevision == revision && !resizeTimer.IsEnabled && !filterTimer.IsEnabled,
                "A late completion or automatic refresh restarted work after Stop.");
            runScan = (_, path, _, _) => { calls++; return Task.FromResult(Fake(path)); };
            await ScanPathAsync(@"G:\Canopy-resume-fixture");
            Expect(calls == 3 && !backgroundStopped && result?.Root.FullPath == @"G:\Canopy-resume-fixture", "An explicit new scan did not resume.");
        }
        finally { runScan = originalRunner; settings.RecentPaths = recent; RecentList.ItemsSource = recent.ToArray(); ShowHome(); }
    }

    private async Task CheckExperienceAsync(string png)
    {
        var originalTheme = settings.Theme;
        var originalReader = readWindowsLightTheme;
        var originalScan = result;
        var originalIndex = viewIndex;
        var originalSelection = selected;
        try
        {
            await ChangeThemeAsync("dark");
            var sameGeometry = Map.CurrentLayout;
            await ChangeThemeAsync("light");
            Expect(settings.LightTheme && ReferenceEquals(sameGeometry, Map.CurrentLayout) && ReferenceEquals(result, originalScan) && ReferenceEquals(viewIndex, originalIndex),
                "Theme change rebuilt geometry, rescanned, or ignored light mode.");
            RootVisual.UpdateLayout(); SaveVisual(RootVisual, png + ".theme-light.png", 1460, 940);
            Expect(AutomationProperties.GetName(ThemeButton).Contains("Світла"), "Theme button has no accessible current state.");
            ThemeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await themeChangeTask;
            Expect(settings.Theme == "dark" && !settings.LightTheme, "Theme button did not cycle light to dark.");
            RootVisual.UpdateLayout(); SaveVisual(RootVisual, png + ".theme-dark.png", 1460, 940);
            readWindowsLightTheme = () => true;
            ThemeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await themeChangeTask;
            Expect(settings.Theme == "auto" && settings.LightTheme, "Automatic theme did not follow Windows light preference.");
            readWindowsLightTheme = () => false; await RefreshWindowsThemeAsync();
            Expect(!settings.LightTheme && settings.Theme == "auto", "Automatic theme ignored a Windows theme change.");
            ThemeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await themeChangeTask;
            Expect(settings.Theme == "light" && settings.LightTheme, "Theme button did not complete its cycle.");
            if (Environment.GetEnvironmentVariable("CANOPY_DATA_DIR") is { Length: > 0 })
            {
                settings.Save(); Expect(AppSettings.Load().Theme == "light", "Theme choice was not persisted.");
            }
            foreach (bool light in new[] { true, false })
            {
                await ChangeThemeAsync(light ? "light" : "dark");
                foreach (var (dialog, name) in new (FormWindow, string)[] { (new AppearanceWindow(settings), "appearance"),
                    (new FilterWindow(filter), "filters"), (new TextWindow("Fixture", new string('x', 5000)), "text"), (new NameWindow("fixture.txt"), "rename") })
                {
                    double width = name == "appearance" ? 590 : 550;
                    if (dialog is AppearanceWindow appearance) appearance.DeveloperTab.IsSelected = true;
                    var size = new Size(width, 420);
                    dialog.DialogRoot.Measure(size); dialog.DialogRoot.Arrange(new Rect(size)); dialog.DialogRoot.UpdateLayout();
                    var bounds = dialog.FooterBar.TransformToAncestor(dialog.DialogRoot).TransformBounds(new Rect(dialog.FooterBar.RenderSize));
                    Expect(bounds.Top >= 0 && bounds.Bottom <= size.Height + .01 && dialog.FormScroll.ActualHeight > 80, "Dialog footer is clipped or leaves no scrollable content.");
                    dialog.FormScroll.ScrollToEnd(); dialog.DialogRoot.UpdateLayout();
                    var after = dialog.FooterBar.TransformToAncestor(dialog.DialogRoot).TransformBounds(new Rect(dialog.FooterBar.RenderSize));
                    Expect(bounds == after, "Dialog actions moved when the form scrolled.");
                    if (name is "appearance" or "filters") Expect(dialog.FormScroll.ScrollableHeight > 0, "Long form fixture did not scroll.");
                    SaveVisual(dialog.DialogRoot, png + $".{name}-{(light ? "light" : "dark")}.png", (int)width, 420);
                }
                // Render the actual menu item templates without opening a native popup.
                var menu = new StackPanel();
                foreach (var source in MainMenuButton.ContextMenu.Items)
                {
                    if (source is MenuItem item) menu.Children.Add(new MenuItem { Header = item.Header, InputGestureText = item.InputGestureText });
                    else menu.Children.Add(new Separator());
                }
                var surface = new Border { Padding = new Thickness(5), Background = (Brush)FindResource("Panel"), Child = menu };
                surface.Measure(new Size(390, 600)); surface.Arrange(new Rect(0, 0, 390, surface.DesiredSize.Height)); surface.UpdateLayout();
                foreach (MenuItem item in menu.Children.OfType<MenuItem>())
                {
                    Expect(item.Template.FindName("IconSlot", item) is FrameworkElement { Visibility: Visibility.Collapsed } &&
                        item.Template.FindName("CheckMark", item) is FrameworkElement { Visibility: Visibility.Collapsed }, "Empty menu icons/check boxes still reserve a visible gutter.");
                }
                SaveVisual(surface, png + $".menu-{(light ? "light" : "dark")}.png", 390, (int)Math.Ceiling(surface.ActualHeight));
            }
            var tile = Map.CurrentLayout.Tiles.First(t => !t.IsGroup && t.Bounds.Width > 5 && t.Bounds.Height > 5 && t.Node.Parent?.Parent is not null && !ReferenceEquals(t.Node.Parent.Parent, current));
            var point = new Point(tile.Bounds.X + tile.Bounds.Width / 2, tile.Bounds.Y + tile.Bounds.Height / 2);
            // Render checks use 96 DPI; the tile and element coordinates coincide.
            var folder = current; int raster = Map.RasterRevision;
            SelectNode(null); await Map.ClickAtAsync(point);
            Expect(ReferenceEquals(selected, Map.FolderInView(tile.Node)), "First map click did not select the highlighted folder at the displayed level.");
            await Map.ClickAtAsync(point);
            Expect(ReferenceEquals(selected, tile.Node) && ReferenceEquals(current, folder) && raster == Map.RasterRevision, "Second separate click navigated or did not show file details.");
            SelectNode(null);
            await Map.ClickAtAsync(point, control: true);
            Expect(selected?.Identity == Map.FolderInView(tile.Node)?.Identity, "Ctrl+click did not select the same folder as a regular click.");
            await Map.ClickAtAsync(point, control: true);
            Expect(ReferenceEquals(selected, tile.Node) && ReferenceEquals(current, folder), "A second Ctrl+click did not select the file in place.");
            var group = Map.FolderInView(tile.Node)!;
            var neighbor = Map.CurrentLayout.Tiles.First(t => !t.IsGroup && t.Node.Identity != tile.Node.Identity &&
                Map.FolderInView(t.Node)?.Identity == group.Identity && t.Bounds.Width > 5 && t.Bounds.Height > 5);
            var neighborPoint = new Point(neighbor.Bounds.X + neighbor.Bounds.Width / 2, neighbor.Bounds.Y + neighbor.Bounds.Height / 2);
            await Map.ClickAtAsync(neighborPoint);
            Expect(ReferenceEquals(selected, neighbor.Node), "Third click on a neighboring file reselected the folder.");
            await Map.ClickAtAsync(point);
            Expect(ReferenceEquals(selected, tile.Node), "Later clicks within the active folder stopped selecting files.");
            var outside = Map.CurrentLayout.Tiles.First(t => !t.IsGroup && Map.FolderInView(t.Node) is { } other && other.Identity != group.Identity &&
                t.Bounds.Width > 5 && t.Bounds.Height > 5);
            var outsidePoint = new Point(outside.Bounds.X + outside.Bounds.Width / 2, outside.Bounds.Y + outside.Bounds.Height / 2);
            await Map.ClickAtAsync(outsidePoint);
            Expect(selected?.Identity == Map.FolderInView(outside.Node)?.Identity, "Clicking a different group did not select its folder first.");
            await Map.ClickAtAsync(outsidePoint);
            Expect(ReferenceEquals(selected, outside.Node), "The next click in the new group did not select its file.");
            await Map.ClickAtAsync(point);
            Expect(selected?.Identity == group.Identity, "Returning to a previous group did not select its folder first.");
            await Map.ClickAtAsync(neighborPoint);
            Expect(ReferenceEquals(selected, neighbor.Node) && ReferenceEquals(current, folder) && raster == Map.RasterRevision,
                "Choosing another file after selecting the folder navigated, rebuilt the map, or selected the folder again.");
            var scanBefore = result; var runner = runScan;
            try
            {
                runScan = (_, _, _, _) => throw new InvalidOperationException("Double-click started a new scan.");
                SelectNode(null); await Map.ClickAtAsync(point); await Map.ClickAtAsync(point, 2);
                var entered = folder!.Children.Single(n => n.IsDirectory && Paths.IsWithin(tile.Node.FullPath, n.FullPath));
                Expect(ReferenceEquals(current, entered) && ReferenceEquals(Map.Root, entered) && ReferenceEquals(selected, entered) &&
                    AddressBox.Text == entered.FullPath && settings.LastFolder == entered.FullPath && ReferenceEquals(result, scanBefore),
                    "Double-click skipped a level or did not update the address using the existing scan.");
                Expect(FilesGrid.Items.Cast<FileRow>().All(row => ReferenceEquals(row.Node.Parent, entered)) &&
                    Map.CurrentLayout.Tiles.All(t => Paths.IsWithin(t.Node.FullPath, entered.FullPath)), "Folder navigation displayed objects from outside the selected folder.");
                RootVisual.UpdateLayout(); SaveVisual(RootVisual, png + ".folder.png", 1460, 940);
                var nextTile = Map.CurrentLayout.Tiles.First(t => ReferenceEquals(t.Node, tile.Node));
                var nextPoint = new Point(nextTile.Bounds.X + nextTile.Bounds.Width / 2, nextTile.Bounds.Y + nextTile.Bounds.Height / 2);
                await Map.ClickAtAsync(nextPoint, 2);
                Expect(ReferenceEquals(current?.Parent, entered), "The second double-click skipped a directory level.");
                int builds = Map.RasterBuilds, statsBuilds = folderViewBuilds, hits = Map.CacheHits;
                await NavigateAsync(entered);
                await NavigateAsync(folder!);
                Expect(Map.RasterBuilds == builds && folderViewBuilds == statsBuilds && Map.CacheHits >= hits + 2,
                    $"Back navigation rebuilt cached data: raster {builds}->{Map.RasterBuilds}, statistics {statsBuilds}->{folderViewBuilds}, hits {hits}->{Map.CacheHits}.");
                var pending = NavigateAsync(entered);
                await NavigateAsync(folder!); await pending;
                Expect(ReferenceEquals(current, folder) && ReferenceEquals(Map.Root, folder), "A late navigation render replaced the latest destination.");
                await Map.ClickAtAsync(point, 2, control: true);
                Expect(ReferenceEquals(current, tile.Node.Parent) && ReferenceEquals(result, scanBefore),
                    "Ctrl+double-click did not open the exact file parent from the existing scan.");
                await NavigateAsync(folder!);
            }
            finally { runScan = runner; }
            SelectNode(null); await ClickFolderRowAsync(tile.Node, 1);
            Expect(ReferenceEquals(selected, tile.Node), "A file row did not select the exact file on its first click.");
            var contrast = settings.LocalContrast;
            try
            {
                settings.LocalContrast = contrast == .3 ? .5 : .3;
                await Map.SetAsync(current!, viewIndex!, settings, CancellationToken.None, animate: true);
                Expect(Map.IsPreviewAnimating, "Preview update did not start its transition.");
                int revision = Map.RasterRevision;
                Map.CancelPendingRender();
                Expect(!Map.IsPreviewAnimating && Map.RasterRevision == revision && Map.CurrentLayout.Tiles.Count > 0,
                    "Cancelling a preview did not freeze its current image and animation.");
            }
            finally { settings.LocalContrast = contrast; await DrawMapAsync(); }
        }
        finally
        {
            readWindowsLightTheme = originalReader; await ChangeThemeAsync(originalTheme ?? "auto"); SelectNode(originalSelection);
        }
    }
}
