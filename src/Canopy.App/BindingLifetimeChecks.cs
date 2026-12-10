using System.Runtime.CompilerServices;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference BoundTreeReference(bool grid)
    {
        var root = new DiskNode { Name = @"C:\BindingFixture", IsDirectory = true };
        var file = new DiskNode { Name = "example.bin", Parent = root, FileCount = 1 };
        root.Children = [file];
        var row = new FileRow(file, ViewIndex.Build(root, SizeMetric.Logical, new(), default), 1);
        if (grid)
        {
            var rows = new ObservableCollection<FileRow> { row };
            var view = CollectionViewSource.GetDefaultView(rows);
            Expect(ReferenceEquals(view.SourceCollection, rows), "Table collection view did not activate.");
        }
        else
        {
            var target = new TextBlock();
            BindingOperations.SetBinding(target, TextBlock.TextProperty, new Binding(nameof(FileRow.Name)) { Source = row });
            Expect(target.Text == "example.bin", "Row binding did not activate.");
        }
        return new WeakReference(root);
    }
    private async Task CheckBindingLifetimeAsync()
    {
        var weak = BoundTreeReference(false); var grid = BoundTreeReference(true);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Expect(!weak.IsAlive, "A discarded table binding retained its entire scan tree.");
        Expect(!grid.IsAlive, "A discarded grid collection retained its entire scan tree.");
    }
}
