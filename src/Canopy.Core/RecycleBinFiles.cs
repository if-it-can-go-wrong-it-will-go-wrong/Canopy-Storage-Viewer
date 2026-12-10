namespace Canopy.Core;

public static class RecycleBinFiles
{
    public const string Category = "Кошик";
    public static void Initialize(DiskNode node)
    {
        if (node.Parent is { } parent)
        {
            node.IsRecycleBin = parent.IsRecycleBin || (parent.Parent is null && IsRoot(parent.Name) && IsBin(node.Name));
            return;
        }
        string path = node.Name.Replace('/', '\\');
        if (path.Length < 4) { node.IsRecycleBin = false; return; }
        int end = path.IndexOf('\\', 3);
        node.IsRecycleBin = path.Length > 3 && IsRoot(path[..3]) && IsBin(end < 0 ? path[3..] : path[3..end]);
    }
    private static bool IsRoot(string path) => path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
    private static bool IsBin(string name) => name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) || name.Equals("RECYCLER", StringComparison.OrdinalIgnoreCase);
}
