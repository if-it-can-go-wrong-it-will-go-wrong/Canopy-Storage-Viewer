using System.Text.Json;
using System.Text.RegularExpressions;

namespace Canopy.Core;

public sealed record AiFileQuestion(string Subject, string Prompt, bool PersonalDataRemoved, string SanitizedPath)
{
    public Uri Url => new("https://chatgpt.com/?q=" + Uri.EscapeDataString(Prompt));
    private static readonly HashSet<string> userRoots = Set("Users|Documents and Settings|home|homes|Profiles");
    private static readonly HashSet<string> sharedProfiles = Set("Public|Default|Default User|All Users|Shared");
    private static readonly HashSet<string> personalFolders = Set("Documents|My Documents|Desktop|Downloads|Pictures|My Pictures|Videos|Music|Contacts|Favorites|Saved Games|Документи|Робочий стіл|Завантаження|Зображення|Відео|Музика|Документы|Рабочий стол|Загрузки|Изображения|Pulpit|Dokumenty|Pobrane|Obrazy|Muzyka");
    private static readonly HashSet<string> sensitiveFolders = Set("Private|Personal|Confidential|Medical|Health|Patients|Clients|Taxes|Banking|Finance|Passwords|Особисте|Приватне|Конфіденційне|Медицина|Пацієнти|Клієнти|Податки|Фінанси|Личное|Prywatne|Osobiste|Klienci|Pacjenci|Podatki");
    private static readonly HashSet<string> technicalFolders = Set("AppData|Local|LocalLow|Roaming|Temp|Cache|Caches|Logs|Windows|System32|SysWOW64|WinSxS|Program Files|Program Files (x86)|ProgramData|Microsoft|Google|Chrome|Mozilla|Firefox|Opera|Steam|SteamLibrary|steamapps|common|Games|GOG Games|Epic Games|node_modules|.git|.svn|.vs|.vscode|.idea|.gradle|.nuget|.npm|__pycache__|venv|.venv|bin|obj|src|lib|build|dist|target|Downloads|Documents|Desktop|Pictures|Videos|Music|Public|Shared|Backups|Archive|Packages|Installer|.ssh|.aws|.azure|.gnupg|.kube");
    private static HashSet<string> Set(string text) => new(text.Split('|'), StringComparer.OrdinalIgnoreCase);
    private static readonly Regex email = new(@"[\p{L}\p{N}._%+\-]+@[\p{L}\p{N}.\-]+\.[\p{L}]{2,}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex sid = new(@"\bS-1-\d+(?:-\d+){2,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex phone = new(@"(?<![\p{L}\p{N}])\+?\d(?:[- .()]?\d){9,14}(?![\p{L}\p{N}])", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static AiFileQuestion Create(DiskNode node, bool english, IEnumerable<string>? localIdentifiers = null)
    {
        string original = node.FullPath.Replace('/', '\\');
        string raw = original;
        bool extendedUnc = raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
        bool extended = !extendedUnc && raw.StartsWith(@"\\?\", StringComparison.Ordinal);
        if (extendedUnc) raw = @"\\" + raw[8..]; else if (extended) raw = raw[4..];
        bool network = raw.StartsWith(@"\\", StringComparison.Ordinal);
        var parts = raw.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var originals = (string[])parts.Clone();
        var identities = new HashSet<string>((localIdentifiers ?? []).Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < parts.Length; i++)
            if (userRoots.Contains(parts[i - 1]) && !sharedProfiles.Contains(parts[i])) identities.Add(parts[i]);
        string Scrub(string value)
        {
            value = email.Replace(value, "account"); value = sid.Replace(value, "account-id"); value = phone.Replace(value, "private-number");
            if (value.Contains('@')) value = Regex.Replace(value, @"[\p{L}\p{N}._%+\-]+@[\p{L}\p{N}.\-]+", "account", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            foreach (string id in identities.OrderByDescending(s => s.Length))
                value = Regex.Replace(value, @"(?<![\p{L}\p{N}])" + Regex.Escape(id) + @"(?![\p{L}\p{N}])", "username", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            return value;
        }
        bool inProfile = false, privateTree = false;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = originals[i]; bool file = !node.IsDirectory && i == parts.Length - 1;
            if (network && i == 0) { parts[i] = "server"; continue; }
            if (network && i == 1 && !technicalFolders.Contains(part)) { parts[i] = "share"; continue; }
            if (i > 0 && userRoots.Contains(originals[i - 1]) && !sharedProfiles.Contains(part))
            { parts[i] = "username"; inProfile = true; continue; }
            if (file)
            {
                // Keep every extension, including uncommon software formats. Mask recognizable
                // personal identifiers in the basename, not arbitrary technical filenames.
                string extension = Path.GetExtension(part);
                parts[i] = Scrub(part[..(part.Length - extension.Length)]) + extension;
                continue;
            }
            bool cloud = part.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) || part.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase) || part.Equals("Dropbox", StringComparison.OrdinalIgnoreCase) || part.StartsWith("Dropbox (", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("Google Drive", StringComparison.OrdinalIgnoreCase) || part.Equals("iCloud Drive", StringComparison.OrdinalIgnoreCase);
            if (cloud)
            {
                parts[i] = part.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ? "OneDrive" : part.StartsWith("Dropbox", StringComparison.OrdinalIgnoreCase) ? "Dropbox" : part;
                privateTree = true; continue;
            }
            if (sensitiveFolders.Contains(part) || (inProfile && personalFolders.Contains(part)))
            { parts[i] = part; privateTree = true; continue; }
            bool browserProfile = i > 0 && originals[i - 1].Equals("User Data", StringComparison.OrdinalIgnoreCase) &&
                (part.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || part.Equals("Default", StringComparison.OrdinalIgnoreCase));
            parts[i] = browserProfile ? "profile" : privateTree && !technicalFolders.Contains(part) ? "private-folder" : Scrub(part);
        }
        string sanitized = (network ? @"\\" : "") + string.Join('\\', parts);
        if (extendedUnc) sanitized = @"\\?\UNC\" + sanitized.TrimStart('\\'); else if (extended) sanitized = @"\\?\" + sanitized;
        if (original.EndsWith('\\') && !sanitized.EndsWith('\\')) sanitized += "\\";
        if (sanitized.Length > 1600) sanitized = sanitized[..150] + @"\…\" + sanitized[^1400..];
        string subject = (english ? (node.IsDirectory ? "Folder: " : "File: ") : (node.IsDirectory ? "Папка: " : "Файл: ")) + parts.LastOrDefault();
        string prompt = english ?
            $"Windows {(node.IsDirectory ? "folder" : "file")}: {JsonSerializer.Serialize(sanitized)}. Explain in English, in 3 short points (up to 80 words): what it is, whether it is safe to delete and under what conditions, and the safest cleanup method. Some personal path parts are placeholders. State uncertainty; a path alone cannot guarantee deletion is safe." :
            $"{(node.IsDirectory ? "Папка" : "Файл")} Windows: {JsonSerializer.Serialize(sanitized)}. Українською, 3 короткі пункти (до 80 слів): що це, чи й за яких умов безпечно видалити, як краще очистити місце. Особисті частини шляху замінено шаблонами. Зазнач невпевненість: сам шлях не гарантує безпечності видалення.";
        return new(subject, prompt, !string.Equals(original, sanitized, StringComparison.Ordinal), sanitized);
    }
}
