using Canopy.Core;
using System.Collections.ObjectModel;

namespace Canopy.App;

public partial class MainWindow
{
    private sealed record FolderView(ViewIndex Index, List<TypeStat> Types, List<DiskNode> Largest, ObservableCollection<FileRow> Rows);
    private readonly SessionCache<DiskNode, FolderView> folderViews = new(MemoryPolicy.FolderCacheBudget, 4, TimeSpan.FromMinutes(5));
    private ViewIndex? folderViewsIndex;
    private int folderViewBuilds, folderViewHits;
    private void ClearFolderViews() { folderViews.Clear(); folderViewsIndex = null; }
    private async Task<FolderView> PrepareFolderViewAsync(DiskNode root, DiskNode directory, ViewIndex? index, SizeMetric metric, FilterSpec selectedFilter, CancellationToken token)
    {
        if (!ReferenceEquals(index, folderViewsIndex)) ClearFolderViews();
        if (index is not null && folderViews.TryGet(directory, out var cached)) { folderViewHits++; return cached; }
        var prepared = await Task.Run(() =>
        {
            using var background = BackgroundWork.Enter();
            var preparedIndex = index ?? ViewIndex.Build(root, metric, selectedFilter, token);
            var stats = Statistics.Collect(directory, preparedIndex, token, groupExtensions: false);
            var rows = new ObservableCollection<FileRow>(directory.Children.Where(preparedIndex.Visible).OrderByDescending(preparedIndex.Weight)
                .Select(n => new FileRow(n, preparedIndex, preparedIndex.Weight(directory))));
            return new FolderView(preparedIndex, stats.Types, stats.Largest, rows);
        }, token);
        token.ThrowIfCancellationRequested();
        folderViewsIndex = prepared.Index; folderViewBuilds++;
        folderViews.Set(directory, prepared, prepared.Rows.Count * 72L + prepared.Types.Count * 200L + prepared.Largest.Count * 8L + 256);
        return prepared;
    }
}
