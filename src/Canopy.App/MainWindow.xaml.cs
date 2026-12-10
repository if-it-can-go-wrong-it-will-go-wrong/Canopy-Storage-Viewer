using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Canopy.Core;
using Microsoft.Win32;

namespace Canopy.App;

public partial class MainWindow : Window
{
    private readonly AppSettings settings = AppSettings.Load();
    private readonly ObservableCollection<DriveRow> drives = [];
    private readonly DispatcherTimer progressTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer filterTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer cacheTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private DiskScanner? scanner;
    private ScanResult? result;
    private DiskNode? current, selected;
    private ViewIndex? viewIndex;
    private FilterSpec filter = new();
    private CancellationTokenSource? scanCts, viewCts;
    private readonly List<DiskNode> history = [];
    private int historyPosition = -1, driveGeneration;
    private bool scanning, previewUpdating, syncing, ready, closing, fileOperation;
    private string scanPath = "";
    private bool readonlyTest;
    private long lastPreviewRevision = -1, lastTablesRevision = -1;
    private double nextPreviewAt;
    private double nextStatusAt, nextTablesAt;
    private bool previewRefreshRequested;
    private int previewFrameCount;
    private readonly List<string> previewMeasurements = [];
    public MainWindow(bool renderCheck = false)
    {
        UiLocalization.Apply(settings.Language);
        InitializeComponent();
        LanguageCombo.SelectedIndex = UiText.IsEnglish ? 1 : 0;
        readonlyTest = renderCheck;
        if (!renderCheck)
        {
            Width = Math.Clamp(settings.WindowWidth, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24));
            Height = Math.Clamp(settings.WindowHeight, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24));
            if (settings.Maximized) WindowState = WindowState.Maximized;
        }
        WorkersCombo.SelectedIndex = settings.WorkerChoice;
        DriveList.ItemsSource = drives;
        HomeDrives.ItemsSource = drives;
        RecentList.ItemsSource = settings.RecentPaths.ToArray();
        ApplyTheme();
        LegendList.ItemsSource = MakeLegend([]);
        Map.Selected += SelectNode;
        Map.RenderBackendChanged += backend =>
        {
            MapBackendLabel.Text = backend.Split(' ', 2)[0];
            MapBackendLabel.ToolTip = backend;
        };
        Map.Clicked += SelectFromMapClick;
        Map.Hovered += n =>
        {
            if (backgroundStopped) return;
            if (n is null) { SetStatus(); return; }
            if (Map.HoveredGroup is { } group)
                StatusText.Text = group.IsCollapsedFolder
                    ? UiText.F("{0}  ·  Згорнута папка: {1} файлів  ·  {2}  ·  Подвійний клік — відкрити", n.FullPath, Display.Count(group.GroupedFiles), Display.Bytes(group.Bytes))
                    : UiText.F("{0}  ·  Дрібні файли: {1}  ·  {2}", n.FullPath, Display.Count(group.GroupedFiles), Display.Bytes(group.Bytes));
            else StatusText.Text = (n.IsDeleted ? UiText.T("Видалено • ") : "") + n.FullPath + "   •   " + Display.Bytes(n.LogicalBytes);
        };
        Map.EnterNode += EnterAsync;
        Map.ContextRequested += (n, _) => ShowFileMenu(n, Map);
        Map.LayoutSizeChanged += () => { if (ready && current is not null && !backgroundStopped) { resizeTimer.Stop(); resizeTimer.Start(); } };
        progressTimer.Tick += async (_, _) => await ShowProgressAsync();
        filterTimer.Tick += async (_, _) => { filterTimer.Stop(); filter = filter with { Search = SearchBox.Text.Trim() }; viewIndex = null; await RefreshViewAsync(); };
        resizeTimer.Tick += async (_, _) => { resizeTimer.Stop(); await DrawMapAsync(); };
        cacheTimer.Tick += (_, _) => { folderViews.TrimExpired(); Map.TrimNavigationCache(); CleanExpiredCheckpoints(); };
        InitializeScanResume(renderCheck);
        if (!renderCheck) cacheTimer.Start();
        Loaded += async (_, _) => { if (!renderCheck) await RefreshDrivesAsync(); };
        SourceInitialized += (_, _) =>
        {
            int dark = settings.LightTheme ? 0 : 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        if (!renderCheck) SystemEvents.UserPreferenceChanged += WindowsThemeChanged;
        Closed += (_, _) => { if (!renderCheck) SystemEvents.UserPreferenceChanged -= WindowsThemeChanged; };
        Closing += WindowClosing;
        ready = true;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void SaveSettings()
    {
        if (readonlyTest) return;
        settings.WorkerChoice = WorkersCombo.SelectedIndex;
        settings.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { settings.WindowWidth = Width; settings.WindowHeight = Height; }
        try { settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = UiText.T("Налаштування не збережено: ") + ex.Message; }
    }
    private void ApplyTheme()
    {
        settings.LightTheme = WindowsTheme.Resolve(settings.Theme, readWindowsLightTheme());
        string[] keys = ["Bg", "Panel", "Raised", "Stroke", "Text", "Muted", "Accent", "AccentDark", "AccentInk", "SelectionBg", "SelectionText", "Warning", "UsageWarning", "UsageCritical"];
        string[] colors = settings.LightTheme ? ["#EDF1F5", "#FFFFFF", "#F0F4F8", "#D2DBE5", "#152438", "#52647A", "#258464", "#D9F0E6", "#FFFFFF", "#D9F0E6", "#163F32", "#955000", "#B56800", "#C8303E"] :
            ["#10151D", "#171E29", "#202938", "#2D3849", "#ECF1F8", "#9AAAC1", "#8BE0C0", "#123B31", "#10241C", "#27483F", "#F0FFF8", "#E6AD61", "#F2AB47", "#FF6474"];
        for (int i = 0; i < keys.Length; ++i) Application.Current.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        foreach (var drive in drives) drive.RefreshLanguage();
        foreach (Window window in Application.Current.Windows) UpdateTitleBar(window, settings.LightTheme);
        RefreshThemeButton(); Map.RefreshOverlay();
        RenderVolumeUsage();
    }
    private async Task RefreshDrivesAsync()
    {
        int generation = ++driveGeneration;
        drives.Clear();
        try
        {
            foreach (var root in Volumes.Roots()) drives.Add(new DriveRow { Path = root, Kind = Volumes.BasicKind(root) });
            await Task.WhenAll(drives.ToArray().Select(async row =>
            {
                var task = Task.Run(() => Volumes.Read(row.Path));
                var completed = await Task.WhenAny(task, Task.Delay(2500));
                if (generation != driveGeneration || closing) return;
                row.Set(completed == task ? await task : null);
                if (row.Volume is { } volume && volumePath is { } path && Paths.Equal(path, row.Path) && probedVolume is null)
                {
                    cachedVolume = volume;
                    UpdateVolumeUsage();
                }
            }));
        }
        catch (Exception ex) { ShowError(ex); }
    }
    public Task ScanPathAsync(string path) => ScanPathAsync(path, null);
    private async Task ScanPathAsync(string path, string? restoreFolder)
    {
        if (closing) return;
        if (fileOperation) { StatusText.Text = UiText.T("Дочекайтеся поточної операції або зупиніть сканування."); return; }
        try { path = Paths.Normalize(path); } catch (Exception ex) { ShowError(ex); return; }
        if (scanning && scanner is not null && Paths.Equal(path, scanPath)) return;
        CancelBackgroundWork();
        long generation = operationGeneration;
        backgroundStopped = false; scanning = true; scanPath = path;
        liveView = null; liveViewGeneration++;
        settings.PendingScanRoot = path;
        loadedSnapshotPath = null; RememberLocation(path);
        resumeNoticeShown = false;
        lastPreviewRevision = lastTablesRevision = displayedMetadataRevision = -1;
        nextPreviewAt = nextStatusAt = nextTablesAt = 0; previewRefreshRequested = false; previewFrameCount = 0;
        previewMeasurements.Clear();
        HomePanel.Visibility = Visibility.Collapsed;
        viewCts?.Cancel(); viewIndex = null; result = null; current = null; selected = null;
        history.Clear(); historyPosition = -1; Map.Clear();
        FilesGrid.ItemsSource = null; LargestGrid.ItemsSource = null; IssuesGrid.ItemsSource = null;
        ActionPanel.IsEnabled = false; AddressBox.Text = path;
        scanCts = new CancellationTokenSource();
        var localCts = scanCts;
        var localScanner = new DiskScanner(); scanner = localScanner;
        MapEmpty.Visibility = Visibility.Collapsed;
        ScanBanner.Visibility = Visibility.Visible; StopButton.Visibility = Visibility.Visible;
        ScanButton.IsEnabled = false; WorkersCombo.IsEnabled = false;
        RefreshFolderButton.IsEnabled = false;
        SearchBox.IsEnabled = false; MetricCombo.IsEnabled = false; FilterButton.IsEnabled = false;
        ViewHeading.Text = Path.GetFileName(path) is { Length: > 0 } name ? name : path;
        ViewMeta.Text = UiText.T("  •  попередня карта");
        ScanProgressText.Text = UiText.T("Читання каталогів…");
        SetScanActivity(true); ResetIssues();
        _ = BeginVolumeRead(path);
        LogicalText.Text = AllocatedText.Text = FilesText.Text = "—"; FoldersText.Text = TimingText.Text = "";
        LogicalHint.Text = UiText.T("Швидке читання файлів"); AllocatedHint.Text = UiText.T("Точний розмір уточнюється окремо");
        SummaryWarning.Visibility = Visibility.Collapsed;
        SelectNode(null); progressTimer.Start();
        var workerCount = new[] { 0, 1, 2, 4, 8, 16 }[Math.Max(0, WorkersCombo.SelectedIndex)];
        try
        {
            var resume = await PrepareResumeAsync(path, localCts.Token);
            if (closing || generation != operationGeneration || localCts.IsCancellationRequested) return;
            if (resume.Cancel)
            {
                StopAllWork();
                return;
            }
            localScanner.ResumeFrom = resume.State;
            var running = runScan(localScanner, path, workerCount, localCts.Token);
            if (resume.Filename is { } filename) checkpointRun = new CheckpointRun(filename, running);
            ScanResult scanned;
            try { scanned = await running; }
            finally { if (checkpointRun?.Scan == running) checkpointRun = null; }
            if (closing || generation != operationGeneration || localCts.IsCancellationRequested) return;
            ShowResumeNotice(localScanner);
            if (!scanned.Cancelled && scanned.Root.EnumerationFinished)
            {
                if (resume.Filename is { } completed)
                {
                    checkpointStore?.Remove(completed);
                    savedThisSession.Remove(completed);
                }
                settings.PendingScanRoot = null;
            }
            scanned.HasDeletedItems |= scanned.Root.HasDeletedDescendants;
            result = scanned;
            scanned.Volume ??= probedVolume;
            settings.Remember(path); RecentList.ItemsSource = settings.RecentPaths.ToArray(); SaveSettings();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (generation == operationGeneration && !closing) ShowError(ex); }
        finally
        {
            if (generation == operationGeneration)
            {
                scanning = false; scanner = null; progressTimer.Stop(); previewUpdating = false;
                Map.CancelPendingRender(); SetScanningControls(false);
            }
            localCts.Dispose(); if (ReferenceEquals(scanCts, localCts)) scanCts = null;
        }
        if (closing || generation != operationGeneration || backgroundStopped) return;
        if (result is not null)
        {
            // Keep a complete logical map through allocation refinement and completion.
            selected = selected is null ? null : DiskScanner.FindNode(result.Root, selected.FullPath);
            var preferredPath = liveView?.FullPath ?? restoreFolder;
            var destination = preferredPath is null ? result.Root : DiskScanner.FindNode(result.Root, preferredPath) ?? result.Root;
            while (destination.IsDeleted && destination.Parent is { } parent) destination = parent;
            if (lastPreviewRevision == localScanner.PreviewRevision && !filter.IsActive && MetricCombo.SelectedIndex == 0)
            {
                var completedIndex = ViewIndex.Build(result.Root, SizeMetric.Logical, filter, default);
                if (Map.FinishPreview(destination, completedIndex)) viewIndex = completedIndex;
            }
            FilesGrid.ItemsSource = LargestGrid.ItemsSource = null; current = null;
            await Task.Run(localScanner.ReleasePreview);
            if (closing || generation != operationGeneration || backgroundStopped) return;
            UpdateSummary(); await NavigateAsync(destination); SetStatus();
        }
        else { MapEmpty.Visibility = Visibility.Visible; EmptyHint.Text = UiText.T("Не вдалося прочитати папку. Перевірте шлях і доступність накопичувача."); }
    }
    private async Task ShowProgressAsync(bool force = false)
    {
        if (!scanning || scanner is null || closing || backgroundStopped) return;
        var engine = scanner; var generation = operationGeneration;
        ShowResumeNotice(engine);
        var navigationGeneration = liveViewGeneration; string? viewPath = liveView?.FullPath;
        var token = scanCts?.Token ?? new CancellationToken(true);
        var p = engine.Progress;
        double elapsed = p.Elapsed.TotalMilliseconds;
        bool network = engine.ActiveProfile?.IsNetwork == true;
        // Keep network counters and the error list on a slower cadence than the map.
        if (force || !network || elapsed >= nextStatusAt)
        {
            nextStatusAt = elapsed + 400;
            UpdateLiveScanStatus(engine, p, network);
        }
        if (force) previewRefreshRequested = true;
        long revision = engine.PreviewRevision;
        bool renderFrame = previewRefreshRequested || (revision != lastPreviewRevision && elapsed >= nextPreviewAt);
        bool refreshTables = network ? previewRefreshRequested || (revision != lastTablesRevision && elapsed >= nextTablesAt) : renderFrame;
        if (previewUpdating || (!renderFrame && !refreshTables)) return;
        previewRefreshRequested = false;
        previewUpdating = true;
        var previewWatch = Stopwatch.StartNew();
        try
        {
            var prepared = await Task.Run(() =>
            {
                using var background = BackgroundWork.Enter();
                token.ThrowIfCancellationRequested();
                long capturedRevision = engine.PreviewRevision;
                var preview = engine.Preview(token);
                if (preview is null) return null;
                var directory = viewPath is null ? preview : DiskScanner.FindNode(preview, viewPath) ?? preview;
                var index = ViewIndex.Build(preview, SizeMetric.Logical, new(), token);
                FileRow[]? rows = null, largest = null;
                if (refreshTables)
                {
                    long total = directory.LogicalBytes;
                    rows = directory.Children.OrderByDescending(n => n.LogicalBytes).Select(n => new FileRow(n, index, total)).ToArray();
                    largest = engine.LargestInPreview(directory, token).Select(n => new FileRow(n, index, total)).ToArray();
                }
                return (Directory: directory, Index: index, Rows: rows, Largest: largest, Revision: capturedRevision) as
                    (DiskNode Directory, ViewIndex Index, FileRow[]? Rows, FileRow[]? Largest, long Revision)?;
            }, token);
            if (prepared is not { } update || !CanPublish()) return;
            if (renderFrame)
                await Map.SetAsync(update.Directory, update.Index, settings, token, animate: true, lowImpactPreview: network);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!CanPublish()) return;
                if (!ReferenceEquals(current, update.Directory))
                {
                    current = update.Directory;
                    AddressBox.Text = current.FullPath; ViewHeading.Text = current.Name;
                }
                if (history.Count == 0 && engine.LiveRoot is { } scanRoot) RememberNavigation(scanRoot, true);
                if (update.Rows is { } rows)
                {
                    syncing = true;
                    try { FilesGrid.ItemsSource = rows; LargestGrid.ItemsSource = update.Largest; }
                    finally { syncing = false; }
                    if (selected is not null)
                    {
                        var pendingClick = lastClickedFile; SelectNode(selected); lastClickedFile = pendingClick;
                    }
                    lastTablesRevision = update.Revision;
                    nextTablesAt = engine.Progress.Elapsed.TotalMilliseconds + 650;
                }
                if (renderFrame)
                {
                    lastPreviewRevision = update.Revision; previewFrameCount++;
                    if (readonlyTest) previewMeasurements.Add($"Preview {previewFrameCount}: {Map.CurrentLayout.Tiles.Count} file tiles, {FilesGrid.Items.Count} folder rows, preparation {previewWatch.Elapsed.TotalMilliseconds:0.0} ms, displayed at {engine.Progress.Elapsed.TotalMilliseconds:0.0} ms");
                }
            }, DispatcherPriority.Background, token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (generation == operationGeneration)
            {
                previewUpdating = false;
                // Back off after expensive frames; never queue overlapping preview work.
                double backoff = network ? Math.Clamp(previewWatch.Elapsed.TotalMilliseconds * 3, 180, 2500) :
                    Math.Clamp(previewWatch.Elapsed.TotalMilliseconds * 1.25, 40, 900);
                if (renderFrame) nextPreviewAt = engine.Progress.Elapsed.TotalMilliseconds + backoff;
            }
        }
        bool CanPublish() => generation == operationGeneration && navigationGeneration == liveViewGeneration && scanning && !backgroundStopped && !closing;
    }
    private void UpdateSummary()
    {
        if (result is null) return;
        var root = result.Root;
        RefreshIssues(() => result.Issues, result.IssueCount);
        ScanProgressText.Text = UiText.T(result.MemoryLimited ? "Читання зупинене для захисту пам’яті. Відкрийте меншу папку й натисніть «Сканувати»." : result.Cancelled ? "Читання зупинене — показано частину даних." : "Читання завершено");
        SummaryWarning.Visibility = result.Cancelled || result.IssueCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        LogicalText.Text = Display.Bytes(root.LogicalBytes);
        AllocatedText.Text = (root.UnknownAllocationCount > 0 ? "≥ " : "") + Display.Bytes(root.AllocatedBytes);
        FilesText.Text = Display.Count(root.FileCount);
        FoldersText.Text = Display.Count(root.DirectoryCount) + UiText.T(" папок");
        LogicalHint.Text = result.Cancelled ? UiText.T("Частковий результат • сканування зупинено") :
            result.IssueCount > 0 ? UiText.F("Неповний облік: {0} помилок", Display.Count(result.IssueCount)) : result.FromSnapshot ? UiText.T("Зі збереженого знімка") : UiText.T("Логічний розмір усіх імен");
        AllocatedHint.Text = root.UnknownAllocationCount > 0 ? UiText.F("Невідомий розмір: {0} файлів", Display.Count(root.UnknownAllocationCount)) :
            result.UnknownIdentityCount > 0 ? UiText.F("Без ID: {0} • можливі повтори", Display.Count(result.UnknownIdentityCount)) :
            result.DuplicateLinkCount > 0 ? UiText.F("{0} повторних посилань враховано один раз", Display.Count(result.DuplicateLinkCount)) : UiText.T("Блоки за даними файлової системи");
        AllocatedHint.ToolTip = AllocatedHint.Text;
        UpdateVolumeUsage();
        TimingText.Text = UiText.F("{0}  ·  {1} файлів/с", Display.Duration(result.Elapsed), Display.Count((long)(root.FileCount / Math.Max(.001, result.Elapsed.TotalSeconds))));
        ShowDeletionNotice();
    }
    private void SetStatus()
    {
        if (scanning || closing || backgroundStopped) return;
        if (result is null) { StatusText.Text = UiText.T("Готово до сканування"); return; }
        if (result.HasDeletedItems) { StatusText.Text = UiText.T("Є видалені об’єкти • показано стан сканування. «Сканувати» — оновити."); return; }
        StatusText.Text = (result.FromSnapshot ? UiText.T("Знімок • лише перегляд") : result.Cancelled ? UiText.T("Зупинено • частковий результат") : UiText.T("Сканування завершено")) +
            UiText.F("  ·  Помилок: {0}  ·  Посилань пропущено: {1}", Display.Count(result.IssueCount), Display.Count(result.LinkCount)) +
            (viewIndex?.Filtered == true ? UiText.T("  ·  Фільтр активний") : "");
    }
    private async Task NavigateAsync(DiskNode node, bool addHistory = true)
    {
        if (!node.IsDirectory || node.IsDeleted) return;
        if (scanning) { await NavigateLiveAsync(node, addHistory); return; }
        CancelFolderRefresh();
        backgroundStopped = false;
        current = node;
        HomePanel.Visibility = Visibility.Collapsed;
        UpdateSummary();
        AddressBox.Text = node.FullPath;
        RememberLocation(node.FullPath);
        RememberNavigation(node, addHistory);
        SelectNode(node); await RefreshViewAsync();
    }
    private async Task RefreshViewAsync()
    {
        if (!ready || current is null || result is null || scanning || closing || backgroundStopped) return;
        viewCts?.Cancel(); viewCts?.Dispose(); viewCts = new();
        var token = viewCts.Token; var root = result.Root; var directory = current;
        var metric = MetricCombo.SelectedIndex == 1 ? SizeMetric.Allocated : SizeMetric.Logical;
        var selectedFilter = filter; var cachedIndex = viewIndex;
        ViewMeta.Text = UiText.T("  •  готую карту…");
        StopButton.Visibility = Visibility.Visible;
        try
        {
            var view = await PrepareFolderViewAsync(root, directory, cachedIndex, metric, selectedFilter, token);
            token.ThrowIfCancellationRequested();
            viewIndex = view.Index;
            FilesGrid.ItemsSource = view.Rows;
            LargestGrid.ItemsSource = new ObservableCollection<FileRow>(view.Largest.Select(n => new FileRow(n, view.Index, view.Index.Weight(directory))));
            LegendList.ItemsSource = MakeLegend(view.Types);
            ViewHeading.Text = directory.Parent is null ? directory.Name : directory.Name;
            ViewMeta.Text = $"  •  {Display.Bytes(view.Index.Weight(directory))}" + (view.Index.Filtered ? UiText.T(" після фільтра") : "");
            FilterButton.Content = view.Index.Filtered ? UiText.T("Фільтри ●") : UiText.T("Фільтри");
            bool empty = view.Index.Weight(directory) == 0;
            MapEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            EmptyTitle.Text = UiText.T("Немає видимих файлів");
            if (empty) EmptyHint.Text = directory.Issue is not null ? UiText.T(directory.Issue) : (view.Index.Filtered ? UiText.T("За цими фільтрами немає файлів із ненульовим розміром. Скиньте фільтри або змініть умови.") :
                UiText.T("У цій папці немає прочитаних файлів із ненульовим розміром. Нульові файли та порожні папки доступні в таблиці."));
            await Map.SetAsync(directory, view.Index, settings, token);
            token.ThrowIfCancellationRequested();
            SelectNode(selected ?? directory); SetStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ShowError(ex); }
        finally { if (viewCts?.Token == token && !scanning) StopButton.Visibility = Visibility.Collapsed; }
    }
    private async Task DrawMapAsync()
    {
        if (current is null || viewIndex is null || scanning || backgroundStopped) return;
        try { await Map.SetAsync(current, viewIndex, settings, viewCts?.Token ?? CancellationToken.None); }
        catch (OperationCanceledException) { }
    }
    private IEnumerable<LegendRow> MakeLegend(IEnumerable<TypeStat> types)
    {
        var totals = types.GroupBy(t => t.Category).ToDictionary(g => g.Key, g => g.Sum(t => t.Bytes));
        return FileKinds.Groups.Select(g => new LegendRow(g.Key, totals.GetValueOrDefault(g.Key),
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(settings.CategoryColors.GetValueOrDefault(g.Key) ?? g.Color))));
    }
    private void SelectNode(DiskNode? node)
    {
        if (!selectingFromClick) lastClickedFile = null;
        selected = node; Map.Select(node);
        ActionPanel.IsEnabled = node is { IsDeleted: false } && !fileOperation && FileActionScan() is not null;
        RefreshAiQuestion();
        SyncFileSelection(node);
        if (node is null)
        {
            DetailName.Text = UiText.T("Нічого не вибрано"); DetailPath.Text = UiText.T("Натисніть прямокутник або рядок у таблиці.");
            DetailSize.Text = "—"; DetailExact.Text = DetailOther.Text = DetailWarning.Text = ""; return;
        }
        DetailName.Text = node.Name + (node.IsDeleted ? UiText.T(" • видалено") : ""); DetailPath.Text = node.FullPath;
        DetailSize.Text = Display.Bytes(node.LogicalBytes); DetailExact.Text = Display.Count(node.LogicalBytes) + UiText.T(" байтів");
        var allocationNode = node.Identity;
        bool allocationPending = scanning && !node.IsDeleted && scanner?.FocusedScopeFinished != true &&
            (allocationNode.UnknownAllocationCount > 0 || (allocationNode.IsDirectory && scanner?.Progress.Refining == false));
        DetailOther.Text = UiText.F("Виділено: {0}{1}\n", allocationPending ? "" : allocationNode.UnknownAllocationCount > 0 ? "≥ " : "",
            allocationPending ? UiText.T("уточнюється…") : Display.Bytes(allocationNode.AllocatedBytes)) +
            (node.IsDirectory ? UiText.F("Файлів: {0}\nПапок: {1}\n", Display.Count(node.FileCount), Display.Count(node.DirectoryCount)) : UiText.F("Тип: {0}\n", (node.Extension.Length == 0 ? UiText.T("без розширення") : node.Extension))) +
            UiText.F("Змінено: {0}\n", (node.ModifiedUtc == DateTime.MinValue ? "—" : node.ModifiedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"))) +
            UiText.F("Атрибути: {0}", node.Attributes);
        DetailWarning.Text = string.Join("\n", new[] { node.Issue is null ? null : UiText.T(node.Issue),
            node.IsRecycleBin ? UiText.T("Кошик Windows: ці файли вже перенесені до кошика, але ще займають місце. Їх можна відновити або остаточно видалити через Кошик.") : SystemFiles.Warning(node) is { } systemWarning ? UiText.T(systemWarning) : null,
            node.IsDeleted ? UiText.T("Видалено. Блок неактивний; розмір залишено на момент сканування. Натисніть «Сканувати», щоб оновити карту.") : null,
            node.IsDuplicateLink ? UiText.T("Жорстке посилання: виділені блоки враховано за іншим іменем; видалення цього імені не гарантує звільнення місця.") : null,
            allocationPending ? UiText.T("Уточнюю фактичний розмір на диску та повторні посилання; карта вже доступна.") :
                allocationNode.UnknownAllocationCount > 0 ? UiText.T("Файлова система не надала розмір на диску для частини файлів.") : null,
            result?.FromSnapshot == true ? UiText.T("Збережений знімок: файлові дії вимкнено. Перескануйте, щоб працювати з актуальними файлами.") : null }.Where(s => s is not null));
    }
    private void SyncFileSelection(DiskNode? node)
    {
        if (syncing) return;
        syncing = true;
        try
        {
            var identity = node?.Identity;
            // Folder rows only contain immediate children. A deep map selection
            // cannot match any row in this table, even on a large directory.
            FilesGrid.SelectedItem = identity is not null && FilesGrid.ItemsSource is IList<FileRow> { Count: > 0 } rows &&
                ReferenceEquals(rows[0].Node.Parent?.Identity, node?.Parent?.Identity)
                ? rows.FirstOrDefault(r => ReferenceEquals(r.Node.Identity, identity)) : null;
            LargestGrid.SelectedItem = identity is not null && LargestGrid.ItemsSource is IEnumerable<FileRow> large
                ? large.FirstOrDefault(r => ReferenceEquals(r.Node.Identity, identity)) : null;
        }
        finally { syncing = false; }
    }
    private async Task EnterAsync(DiskNode node)
    {
        if (node.IsDeleted) { SelectNode(node); StatusText.Text = UiText.T("Цей об’єкт уже видалено. Перескануйте, щоб оновити дані."); return; }
        if (node.IsDirectory && !node.IsLink) await NavigateAsync(node);
        else if (node.Parent is not null) { await NavigateAsync(node.Parent); SelectNode(node); }
    }
    private async Task GoAddressAsync()
    {
        string path;
        try { path = Paths.Normalize(AddressBox.Text); } catch (Exception ex) { ShowError(ex); return; }
        if (FileActionScan()?.Root is { } scanRoot && Paths.IsWithin(path, scanRoot.FullPath))
        {
            var relative = Path.GetRelativePath(scanRoot.FullPath, path);
            var node = scanRoot;
            if (relative != ".")
                foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    node = node.Children.FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
                    if (node is null) break;
                }
            if (node is not null) { await EnterAsync(node); return; }
        }
        await ScanPathAsync(path);
    }
    private void ShowHome()
    {
        CancelBackgroundWork(); backgroundStopped = false;
        result = null; viewIndex = null; liveView = null; history.Clear(); historyPosition = -1;
        ResetIssues(); ScanProgressText.Text = UiText.T("Готово до сканування");
        viewCts?.Cancel(); current = selected = null; Map.Clear(); AddressBox.Clear();
        HomePanel.Visibility = Visibility.Visible;
        LogicalText.Text = AllocatedText.Text = FilesText.Text = FreeText.Text = "—";
        LogicalHint.Text = UiText.T("Розмір файлів обраної папки");
        SummaryWarning.Visibility = Visibility.Collapsed;
        AllocatedHint.Text = UiText.T("Блоки за даними файлової системи");
        FoldersText.Text = UiText.T("Оберіть диск для аналізу");
        ResetVolumeUsage();
        LegendList.ItemsSource = MakeLegend([]);
        TimingText.Text = UiText.T("Клік — папка файла  ·  Ще клік — файл  ·  Подвійний — на рівень усередину");
        FilesGrid.ItemsSource = LargestGrid.ItemsSource = IssuesGrid.ItemsSource = null;
        MapEmpty.Visibility = Visibility.Visible; EmptyHint.Text = UiText.T("Оберіть накопичувач ліворуч або відкрийте папку. Кожен прямокутник на карті — файл; його площа відповідає розміру.");
        ViewHeading.Text = UiText.T("Усі накопичувачі"); ViewMeta.Text = ""; SelectNode(null);
        StatusText.Text = UiText.T("Оберіть диск або папку. Для мережевого сховища введіть \\\\server\\share в адресний рядок.");
    }
    private void ShowError(Exception ex)
    {
        StatusText.Text = UiText.T(ex.Message);
        if (!readonlyTest) MessageBox.Show(this, UiText.T(ex.Message), "Canopy", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (fileOperation) return;
        var dialog = new OpenFolderDialog { Title = UiText.T("Оберіть папку для аналізу"), Multiselect = false };
        if (dialog.ShowDialog(this) == true) await ScanPathAsync(dialog.FolderName);
    }
    private async void Scan_Click(object sender, RoutedEventArgs e) { if (string.IsNullOrWhiteSpace(AddressBox.Text)) OpenFolder_Click(sender, e); else await ScanPathAsync(AddressBox.Text); }
    private void Stop_Click(object sender, RoutedEventArgs e) => StopAllWork();
    private async void Drive_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string path }) await ScanPathAsync(path); }
    private async void Recent_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string path }) await ScanPathAsync(path); }
    private async void Quick_Click(object sender, RoutedEventArgs e)
    {
        var path = (sender as FrameworkElement)?.Tag?.ToString() == "Downloads" ? ShellActions.DownloadsPath() : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        await ScanPathAsync(path);
    }
    private async void Go_Click(object sender, RoutedEventArgs e) => await GoAddressAsync();
    private async void Address_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { await GoAddressAsync(); e.Handled = true; } }
    private void Home_Click(object sender, RoutedEventArgs e) => ShowHome();
    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (current is null) return;
        if (current.Parent is { } parent) await NavigateAsync(parent);
        else if (Path.GetDirectoryName(current.FullPath) is { } p) await ScanPathAsync(p);
        else ShowHome();
    }
    private async void Back_Click(object sender, RoutedEventArgs e) { if (historyPosition > 0) await NavigateAsync(history[--historyPosition], false); }
    private async void Forward_Click(object sender, RoutedEventArgs e) { if (historyPosition + 1 < history.Count) await NavigateAsync(history[++historyPosition], false); }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshCurrentFolderAsync();
    private async void RefreshDrives_Click(object sender, RoutedEventArgs e) => await RefreshDrivesAsync();
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (ready && !scanning) { filterTimer.Stop(); filterTimer.Start(); } }
    private async void ViewOptions_Changed(object sender, SelectionChangedEventArgs e) { if (ready) { viewIndex = null; await RefreshViewAsync(); } }
    private void Files_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!syncing && sender is DataGrid { SelectedItem: FileRow row }) SelectNode(row.Node); }
    private async void Files_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: FileRow row } && FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is not null) await EnterAsync(row.Node);
    }
    private void Files_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is FileRow row)
        { grid.SelectedItem = row; SelectNode(row.Node); ShowFileMenu(row.Node, grid); e.Handled = true; }
    }
    private static T? FindAncestor<T>(DependencyObject? n) where T : DependencyObject
    { while (n is not null) { if (n is T found) return found; n = VisualTreeHelper.GetParent(n); } return null; }
    private void Files_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (sender is not DataGrid grid || string.IsNullOrEmpty(e.Column.SortMemberPath)) return;
        e.Handled = true;
        var direction = e.Column.SortDirection == ListSortDirection.Descending ? ListSortDirection.Ascending : ListSortDirection.Descending;
        var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        if (view is null) return;
        view.SortDescriptions.Clear(); view.SortDescriptions.Add(new SortDescription(e.Column.SortMemberPath, direction));
        foreach (var column in grid.Columns) column.SortDirection = null;
        e.Column.SortDirection = direction;
    }
    private async void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string category })
        { filter = filter with { Category = filter.Category == category ? null : category, Extension = null }; viewIndex = null; await RefreshViewAsync(); }
    }
    private async void ResetFilter_Click(object sender, RoutedEventArgs e)
    {
        filterTimer.Stop(); filter = new(); SearchBox.Text = ""; filterTimer.Stop(); viewIndex = null; await RefreshViewAsync();
    }
    private async void Filter_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FilterWindow(filter) { Owner = this };
        if (dialog.ShowDialog() == true) { filter = dialog.Value with { Search = SearchBox.Text.Trim() }; viewIndex = null; await RefreshViewAsync(); }
    }
    private async void Appearance_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AppearanceWindow(settings) { Owner = this };
        if (dialog.ShowDialog() == true) await ApplyAppearanceAsync();
    }
    private async Task ApplyAppearanceAsync()
    {
        ApplyTheme(); SaveSettings();
        try
        {
            // Redraw frozen/live data without restarting a stopped or active scan.
            if (scanning || backgroundStopped) await Map.RedrawAsync(settings);
            else await RefreshViewAsync();
        }
        catch (OperationCanceledException) { } // A newer preview uses the same saved settings.
    }
    private void Menu_Click(object sender, RoutedEventArgs e)
    { if (sender is Button { ContextMenu: { } menu } button) { menu.PlacementTarget = button; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; } }
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (control && key == Key.L) { AddressBox.Focus(); AddressBox.SelectAll(); }
        else if (control && key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); }
        else if (control && key == Key.O && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) LoadSnapshot_Click(this, new());
        else if (control && key == Key.O) OpenFolder_Click(this, new());
        else if (control && key == Key.S) SaveSnapshot_Click(this, new());
        else if (key == Key.F5) Refresh_Click(this, new());
        else if (key == Key.F1) Help_Click(this, new());
        else if (alt && key == Key.Left) Back_Click(this, new());
        else if (alt && key == Key.Right) Forward_Click(this, new());
        else if (alt && key == Key.Up) Up_Click(this, new());
        else if (alt && key == Key.Home) ShowHome();
        else if (key == Key.Escape && (scanning || StopButton.Visibility == Visibility.Visible)) Stop_Click(this, new());
        else if (Keyboard.FocusedElement is not TextBox && key == Key.Delete) Delete_Click(this, new());
        else if (Keyboard.FocusedElement is not TextBox && key == Key.F2) Rename_Click(this, new());
        else return;
        e.Handled = true;
    }
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        { if (paths[0].EndsWith(".canopy", StringComparison.OrdinalIgnoreCase)) await LoadSnapshotPathAsync(paths[0]); else await ScanPathAsync(Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0])!); }
    }
    public async Task RenderCheckAsync(string path, string png)
    {
        readonlyTest = true;
        await CheckBindingLifetimeAsync();
        await CheckStopAndSwitchAsync();
        await RefreshDrivesAsync();
        var size = new Size(1460, 940);
        RootVisual.Measure(size); RootVisual.Arrange(new Rect(size)); RootVisual.UpdateLayout();
        await CheckSessionAndLiveActionsAsync();
        await CheckLiveNavigationAndCacheAsync();
        await CheckRefinementUiAsync(png);
        await CheckVolumeUsageAsync(png);
        await CheckScanResumeWorkflowAsync(png);
        var firstViewWatch = Stopwatch.StartNew();
        var heartbeatGaps = new List<double>(); double lastHeartbeat = 0;
        var heartbeat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        heartbeat.Tick += (_, _) => { double now = firstViewWatch.Elapsed.TotalMilliseconds; heartbeatGaps.Add(now - lastHeartbeat); lastHeartbeat = now; };
        heartbeat.Start();
        try
        {
            if (path.EndsWith(".canopy", StringComparison.OrdinalIgnoreCase)) await LoadSnapshotPathAsync(path);
            else await ScanPathAsync(path);
            RootVisual.Measure(size); RootVisual.Arrange(new Rect(size)); RootVisual.UpdateLayout();
            await DrawMapAsync(); RootVisual.UpdateLayout();
        }
        finally { heartbeat.Stop(); firstViewWatch.Stop(); }
        SaveVisual(RootVisual, png, 1460, 940);
        if (result is null || current is null || FilesGrid.Items.Count == 0 || Map.CurrentLayout.Tiles.Count == 0)
            throw new InvalidOperationException(UiText.T("Перевірка інтерфейсу: немає даних або карти."));
        var interactionReport = $"Map renderer: {Map.RenderBackend}\n" + await CheckInteractionAndLanguagesAsync(png);
        CheckStatusAndLayout(png);
        await CheckRecycleAppearanceAsync(png);
        await CheckFolderLodNavigationAsync();
        interactionReport += "Folder LOD keeps exact totals, selects the represented folder and reveals its cached files on double-click: PASS\n";
        interactionReport += "Recycle hatch stays continuous across window resizing and fractional DPI; file hit targets remain selectable: PASS\n";
        await CheckDriveCapacityColorsAsync(png);
        var gaps = heartbeatGaps.Order().ToArray();
        interactionReport += gaps.Length == 0 ? "No UI heartbeat samples captured.\n" :
            $"UI heartbeat during scan/map preparation, samples: {gaps.Length}; median gap ms: {gaps[gaps.Length / 2]:0.0}; p95 ms: {gaps[(int)((gaps.Length - 1) * .95)]:0.0}; max ms: {gaps[^1]:0.0}\n";
        interactionReport += "Last nested folder/snapshot restore, persisted Stop, explicit path override, live file actions and mutation consistency: PASS (no real file mutations)\n";
        interactionReport += "Live folder-row navigation pauses outer work, reuses discovered nodes on return, and reads each directory once; session cache eviction, expiry and cleanup: PASS\n";
        interactionReport += "Two-stage scan: full logical preview before allocation, live details, unchanged raster during refinement/completion, released preview folders, and Stop during refinement: PASS\n";
        await CheckExperienceAsync(png);
        await CheckListSelectionAsync(png);
        interactionReport += "First-click exact file selection and synchronized row/map/details in largest files, folder contents and error rows; repeated clicks, keyboard, duplicate names and missing paths: PASS\n";
        await CheckRendererSelectionAsync();
        interactionReport += "GPU/CPU settings selector, UA/EN captions, persistence, immediate live/stopped redraw, unchanged geometry/selection/scan data, cache invalidation and latest-render ordering: PASS\n";
        await CheckDeveloperAppearanceAsync(png);
        interactionReport += "Developer tab and editing lock, staged defaults reset, preserved general options, brightness persistence and cached geometry, CPU/GPU brightness agreement: PASS\n";
        interactionReport += "Volume capacity appears before scan completion, with exact category, remaining-used and free-space segments: PASS\n";
        interactionReport += "Scan checkpoints on switch and close, same-session automatic resume with a transient notice, restart confirmation, start-over and 24-hour expiration: PASS\n";
        await CheckDeletionWithoutRescanAsync(png);
        interactionReport += "Deleted file/folder markers, failure/cancel behavior, disabled actions and unchanged map without rescan: PASS (no real files deleted)\n";
        interactionReport += "Stop/switch/late-result isolation, no automatic restart, themes, fixed dialog actions, folder-first selection, one-level double-click navigation, cached statistics/pixels and latest-navigation ordering: PASS\n";
        // Exercise navigation, selection, search and metric changes against the actual controls.
        var child = current.Children.FirstOrDefault(n => n.IsDirectory && n.FileCount > 0);
        if (child is not null) { await NavigateAsync(child); await NavigateAsync(result.Root); }
        var file = result.Root.Walk().FirstOrDefault(n => !n.IsDirectory);
        if (file is not null)
        {
            SelectNode(file);
            if (DetailPath.Text != file.FullPath) throw new InvalidOperationException(UiText.T("Панель деталей не синхронізована."));
        }
        filter = new FilterSpec { Search = "canopy-no-such-file-71a9" }; viewIndex = null; await RefreshViewAsync();
        if (FilesGrid.Items.Count != 0) throw new InvalidOperationException(UiText.T("Фільтр не застосувався."));
        filter = new(); viewIndex = null; await RefreshViewAsync();
        // Compare the allocated-size mode, then render the minimum supported window size.
        MetricCombo.SelectedIndex = 1; viewIndex = null; await RefreshViewAsync();
        if (viewIndex?.Metric != SizeMetric.Allocated) throw new InvalidOperationException(UiText.T("Режим виділеного розміру не застосувався."));
        MetricCombo.SelectedIndex = 0; viewIndex = null; await RefreshViewAsync();
        RootVisual.Measure(new Size(1100, 710)); RootVisual.Arrange(new Rect(0, 0, 1100, 710)); RootVisual.UpdateLayout();
        await DrawMapAsync();
        SaveVisual(RootVisual, png + ".compact.png", 1100, 710);
        if (TopBar.ActualHeight > 44 || SummaryBar.ActualHeight > 32 || AddressBox.ActualWidth < 140 || Map.ActualHeight < 250)
            throw new InvalidOperationException("Compact window did not leave sufficient space for the map.");
        RootVisual.Measure(size); RootVisual.Arrange(new Rect(size)); RootVisual.UpdateLayout();
        settings.Theme = "light"; ApplyTheme(); await DrawMapAsync();
        SaveVisual(RootVisual, png + ".light.png", 1460, 940);
        settings.Theme = "dark"; ApplyTheme();
        var checkedResult = result!;
        ShowHome(); RootVisual.UpdateLayout();
        SaveVisual(RootVisual, png + ".home.png", 1460, 940);
        var report = $"UI render, map, table, selection, navigation, filter, size modes, compact layout, themes and drive overview: PASS\nFiles: {checkedResult.Root.FileCount}\nBytes: {checkedResult.Root.LogicalBytes}\nAllocated: {checkedResult.Root.AllocatedBytes}\nNative directories: {checkedResult.NativeDirectoryCount}\nFallback: {checkedResult.FallbackDirectoryCount}\nErrors: {checkedResult.IssueCount}\nScan seconds: {checkedResult.Elapsed.TotalSeconds:0.000}\nFirst view seconds: {firstViewWatch.Elapsed.TotalSeconds:0.000}\n";
        File.WriteAllText(png + ".test.txt", report + interactionReport + string.Join("\n", previewMeasurements) + "\n");
    }
    internal static void SaveVisual(Visual visual, string path, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
