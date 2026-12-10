namespace Canopy.Core;

public sealed partial class DiskScanner
{
    private readonly ManualResetEventSlim mutationReady = new(true);
    private sealed class MutationPause(ManualResetEventSlim ready) : IDisposable
    {
        public void Dispose() => ready.Set();
    }
    public IDisposable PauseForMutation()
    {
        mutationReady.Reset();
        return new MutationPause(mutationReady);
    }
    public static DiskNode? FindNode(DiskNode root, string path)
    {
        if (!Paths.IsWithin(path, root.FullPath)) return null;
        string relative = Path.GetRelativePath(root.FullPath, path);
        var node = root;
        if (relative == ".") return node;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            node = Volatile.Read(ref node.Children).FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
            if (node is null) return null;
        }
        return node;
    }
    public void RenameKnownNode(DiskNode node, string name)
    {
        lock (previewGate)
        {
            var copy = previewRoot is null ? null : FindNode(previewRoot, node.FullPath);
            node.Name = name;
            Interlocked.Increment(ref mutationRevision);
            SystemFiles.Reclassify(node);
            if (copy is not null) { copy.Name = name; SystemFiles.Reclassify(copy); }
            Interlocked.Increment(ref previewRevision);
        }
    }
    public static void MarkDeleted(DiskNode node)
    {
        node.IsDeleted = true; // In-flight readers stop before accepting another entry.
        foreach (var descendant in node.Walk()) descendant.IsDeleted = true;
        for (var ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent) ancestor.HasDeletedDescendants = true;
    }
    public void DeleteKnownNode(DiskNode node)
    {
        lock (previewGate)
        {
            MarkDeleted(node);
            Interlocked.Increment(ref mutationRevision);
            var copy = previewRoot is null ? null : FindNode(previewRoot, node.FullPath);
            if (copy is not null) MarkDeleted(copy);
            Interlocked.Increment(ref previewRevision);
        }
    }
}
