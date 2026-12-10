namespace Canopy.Core;

public static class SystemFiles
{
    public const string Category = "Системні файли Windows";
    private static readonly HashSet<string> rootNames = new(StringComparer.OrdinalIgnoreCase)
    { "Windows", "Windows.old", "Boot", "Recovery", "System Volume Information", "$WinREAgent", "$WINDOWS.~BT", "$WINDOWS.~WS", "pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT" };

    private static bool IsDriveRoot(string path) => path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
    private static bool IsSystemPath(string path)
    {
        path = path.Replace('/', '\\');
        if (path.Length < 4 || !IsDriveRoot(path[..3])) return false;
        int end = path.IndexOf('\\', 3);
        return rootNames.Contains(end < 0 ? path[3..] : path[3..end]);
    }
    public static void Initialize(DiskNode node)
    {
        node.IsSystemLocation = node.Parent is { } parent
            ? parent.IsSystemLocation || (parent.Parent is null && IsDriveRoot(parent.Name) && rootNames.Contains(node.Name))
            : IsSystemPath(node.Name);
        RecycleBinFiles.Initialize(node);
    }
    public static void Reclassify(DiskNode node)
    { foreach (var item in node.Walk()) Initialize(item); }
    public static bool IsSystem(DiskNode node) => node.IsSystemLocation || (node.Attributes & FileAttributes.System) != 0;
    public static string? Warning(DiskNode node) => !IsSystem(node) ? null : node.IsSystemLocation
        ? "Системне розташування Windows. Ручне видалення або перейменування може порушити роботу системи. Очищайте через засоби Windows; ця позначка не визначає безпечність кожного файла."
        : "Windows позначає цей об’єкт атрибутом System. Не змінюйте його без перевірки призначення; відсутність цієї позначки в інших файлів не означає, що їх безпечно видаляти.";
}
