using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private void CheckStatusAndLayout(string png)
    {
        RootVisual.UpdateLayout();
        Rect Area(FrameworkElement item) => item.TransformToAncestor(RootVisual).TransformBounds(new Rect(item.RenderSize));
        Expect(Area(ScanBanner).Bottom <= Area(MapPanel).Top && !ScanActivity.IsIndeterminate, "Status overlaps the map or animates after completion.");
        Expect(ResultsTabs.SelectedIndex == 0 && FolderContentsPane.ActualWidth > 0 && LargestPane.ActualWidth > 0 && Area(FolderContentsPane).Right <= Area(LargestPane).Left,
            "Folder contents and largest files are not visible side by side.");
        var previous = visibleIssues; var count = visibleIssueCount; var original = result;
        try
        {
            result = new ScanResult { Root = original!.Root, StartedUtc = DateTime.UtcNow, Elapsed = TimeSpan.Zero,
                IssueCount = 3, Issues = [new ScanIssue(@"C:\Example\Restricted", "Access denied (test)")] };
            RefreshIssues(() => Array.Empty<ScanIssue>(), 3);
            Issues_Click(this, new()); RootVisual.UpdateLayout();
            Expect(ResultsTabs.SelectedItem == ErrorsTab && IssuesGrid.Items.Count == 1 && IssuesSummary.Text.Contains("3"),
                "Error shortcut did not display paths and the complete error count.");
            SaveVisual(RootVisual, png + ".errors.png", 1460, 940);
        }
        finally { result = original; visibleIssues = previous; visibleIssueCount = count; RefreshIssuesCaption(); ResultsTabs.SelectedIndex = 0; RootVisual.UpdateLayout(); }
    }
}
