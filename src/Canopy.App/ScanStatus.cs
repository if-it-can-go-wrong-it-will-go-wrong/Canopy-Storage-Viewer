using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Collections.ObjectModel;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private long displayedMetadataRevision = -1;
    private IReadOnlyList<ScanIssue> visibleIssues = [];
    private long visibleIssueCount;
    private sealed record IssueRow(string Path, string Message);

    private void Issues_LeftClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is not IssueRow row) return;
        e.Handled = true; grid.Focus();
        if (!ReferenceEquals(grid.SelectedItem, row)) grid.SelectedItem = row;
        else SelectIssue(row);
    }
    private void Issues_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && sender is DataGrid { SelectedItem: IssueRow row }) SelectIssue(row);
    }
    private void SelectIssue(IssueRow row)
    {
        // Resolve only the recorded path in memory, including live previews.
        // An unreadable/missing object must never select its parent instead.
        var node = Map.Root is { } displayed ? DiskScanner.FindNode(displayed, row.Path) : null;
        if (node is null && (scanner?.LiveRoot ?? result?.Root) is { } root)
            node = DiskScanner.FindNode(root, row.Path);
        SelectNode(node);
        if (node is null) StatusText.Text = row.Path + " · " + row.Message;
    }

    private void UpdateLiveScanStatus(DiskScanner engine, ScanProgress progress, bool network)
    {
        LogicalText.Text = Display.Bytes(progress.LogicalBytes); FilesText.Text = Display.Count(progress.Files);
        FoldersText.Text = Display.Count(progress.Directories) + UiText.T(" папок");
        TimingText.Text = Display.Duration(progress.Elapsed);
        ScanProgressText.Text = UiText.F("{0} файлів  ·  {1}  ·  {2} помилок", Display.Count(progress.Files), Display.Bytes(progress.LogicalBytes), Display.Count(progress.Errors));
        if (progress.Refining) ScanProgressText.Text = UiText.F("Карта доступна · уточнюю розмір на диску: {0} / {1} папок  ·  {2} помилок",
            Display.Count(progress.RefinedDirectories), Display.Count(progress.RefinementDirectories), Display.Count(progress.Errors));
        if (engine.LiveRoot is { } liveRoot)
        {
            long unknown = Interlocked.Read(ref liveRoot.UnknownAllocationCount), allocated = Interlocked.Read(ref liveRoot.AllocatedBytes);
            AllocatedText.Text = allocated == 0 && (unknown > 0 || (!network && !progress.Refining)) ? "…" : (unknown > 0 ? "≥ " : "") + Display.Bytes(allocated);
            AllocatedHint.Text = network && unknown > 0 ? UiText.T("Сервер не надав точний розмір") :
                !network && (unknown > 0 || !progress.Refining) ? UiText.T("Точний розмір уточнюється окремо") : UiText.T("Блоки за даними файлової системи");
            AllocatedHint.ToolTip = AllocatedHint.Text;
        }
        if (selected is not null && engine.MetadataRevision != displayedMetadataRevision)
        {
            displayedMetadataRevision = engine.MetadataRevision;
            var click = lastClickedFile; SelectNode(selected); lastClickedFile = click;
        }
        bool focusedFinished = engine.FocusedScopeFinished;
        SetScanActivity(!focusedFinished);
        RefreshIssues(engine.ReadIssues, progress.Errors);
        if (focusedFinished) ScanProgressText.Text = UiText.T("Папку прочитано. Поверніться вгору, щоб продовжити читання інших папок.");
        else if (engine.HasFocusedScope) ScanProgressText.Text += UiText.T("  ·  читаю відкриту папку");
        if (!Map.HasHoveredNode) StatusText.Text = focusedFinished ? ScanProgressText.Text : progress.CurrentPath;
    }

    private void SetScanActivity(bool active)
    {
        ScanActivity.IsIndeterminate = active;
        ScanActivity.Visibility = active ? Visibility.Visible : Visibility.Hidden;
    }
    private void ResetIssues()
    {
        visibleIssues = []; visibleIssueCount = 0;
        IssuesGrid.ItemsSource = null; ResultsTabs.SelectedIndex = 0;
        RefreshIssuesCaption();
    }
    private void RefreshIssues(Func<IReadOnlyList<ScanIssue>> read, long total)
    {
        if (total == 0 && visibleIssueCount == 0) return;
        var entries = read();
        // A worker can increment the count just before publishing its issue record.
        if (total == visibleIssueCount && entries.SequenceEqual(visibleIssues)) return;
        visibleIssueCount = total; visibleIssues = entries; RefreshIssuesCaption();
    }
    private void RefreshIssuesCaption()
    {
        var label = UiText.F("Помилки ({0})", Display.Count(visibleIssueCount));
        ErrorsTab.Header = label;
        IssuesSummary.Text = visibleIssueCount == 0 ? UiText.T("Помилок читання немає.") :
            UiText.F("Помилок: {0}. Показано: {1}. Шляхи стосуються всього поточного сканування.", Display.Count(visibleIssueCount), Display.Count(visibleIssues.Count));
        if (visibleIssueCount > visibleIssues.Count)
            IssuesSummary.Text += UiText.T(" Решта помилок враховані в лічильнику; список обмежений, щоб не перевантажувати пам’ять.");
        IssuesGrid.ItemsSource = new ObservableCollection<IssueRow>(visibleIssues.Select(i => new IssueRow(i.Path, UiText.T(i.Message))));
    }
}
