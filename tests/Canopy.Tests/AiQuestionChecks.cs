using Canopy.Core;

internal static partial class Program
{
    private static void CheckAiQuestions()
    {
        static DiskNode At(string path, string name) => new() { Name = name, Parent = new() { Name = path, IsDirectory = true } };
        static AiFileQuestion Ask(DiskNode node, bool en = false, params string[] ids) => AiFileQuestion.Create(node, en, ids);
        var system = Ask(At(@"C:\Users\Alice Smith\AppData\Local\Microsoft", "pagefile.sys"));
        Check(system.SanitizedPath == @"C:\Users\username\AppData\Local\Microsoft\pagefile.sys" && !system.Prompt.Contains("Alice"), "AI replaces profile username and retains useful full path");
        Check(system.Prompt.Contains("до 80 слів") && system.Prompt.Contains("Українською") && system.Prompt.Length < 650, "AI short Ukrainian question");
        var en = Ask(At(@"C:\Windows", "ntoskrnl.exe"), true);
        Check(en.Prompt.Contains("in English") && en.Prompt.Contains("safe to delete") && !en.Prompt.Any(c => c >= '\u0400' && c <= '\u04ff'), "AI English question");
        Check(en.Url.Scheme == "https" && en.Url.Host == "chatgpt.com" && Uri.UnescapeDataString(en.Url.Query[3..]) == en.Prompt && en.Url.Fragment == "", "AI fixed website and encoded query");
        foreach (var name in new[] { "basegame_4_gamedata.archive", "weights.safetensors", "my-custom-module.dll", "cache.unknownextension", "file", "input&model=paid#fragment.bin" })
        {
            var q = Ask(At(@"D:\Games\Cyberpunk 2077\archive\pc\content", name));
            Check(q.SanitizedPath.EndsWith(name) && q.SanitizedPath.Contains("Cyberpunk 2077") && !q.PersonalDataRemoved, "AI retains technical name and extension: " + name);
        }
        foreach (var path in new[] { @"C:\Users\Alice", @"C:\Documents and Settings\Alice", @"D:\Profiles\Alice", @"\\NAS\homes\Alice" })
        {
            var q = Ask(At(path, "settings.dat"));
            Check(!q.SanitizedPath.Contains("Alice") && q.SanitizedPath.EndsWith("settings.dat"), "AI profile variants: " + path.Split('\\')[^2]);
        }
        var userFile = Ask(At(@"C:\Users\Alice\AppData\Local", "Alice-cache.bin"));
        Check(userFile.SanitizedPath.EndsWith("username-cache.bin"), "AI replaces profile identifier in filename without losing extension");
        var local = Ask(At(@"D:\Projects\Alice tools", "data.db"), true, "Alice");
        Check(local.SanitizedPath == @"D:\Projects\username tools\data.db", "AI known local username outside Users");
        var publicPath = Ask(At(@"C:\Users\Public\Documents\Manuals", "manual.pdf"));
        Check(publicPath.SanitizedPath.Contains(@"Users\Public\Documents\Manuals"), "AI preserves shared public profile");
        var documents = Ask(At(@"C:\Users\Alice\Documents\Client Acme\Contract 2026", "report.pdf"));
        Check(documents.SanitizedPath == @"C:\Users\username\Documents\private-folder\private-folder\report.pdf", "AI hides private document subfolders but retains filename and extension");
        var clients = Ask(At(@"D:\Clients\Acme Corporation", "invoice.xlsx"));
        Check(!clients.SanitizedPath.Contains("Acme") && clients.SanitizedPath.EndsWith("invoice.xlsx"), "AI private business folders outside profiles");
        var cloud = Ask(At(@"C:\Users\Alice\OneDrive - Secret Company\Family trip", "photo.heic"));
        Check(!cloud.SanitizedPath.Contains("Secret") && !cloud.SanitizedPath.Contains("Family") && cloud.SanitizedPath.EndsWith("photo.heic"), "AI cloud organization and personal subfolder names");
        var mail = Ask(At(@"C:\App\Accounts\alice@example.com", "alice@example.com.pdf"));
        Check(!mail.SanitizedPath.Contains('@') && mail.SanitizedPath.EndsWith("account.pdf"), "AI email in directories and filename");
        var emailExtension = Ask(At(@"D:\", "alice@example.com"));
        Check(emailExtension.SanitizedPath.EndsWith("account.com"), "AI email-shaped filename still preserves extension");
        var ids = Ask(At(@"D:\Accounts\S-1-5-21-123456789-222222222-333333333-1001\+380501234567", "data.json"));
        Check(!ids.SanitizedPath.Contains("S-1-5") && !ids.SanitizedPath.Contains("38050") && ids.SanitizedPath.EndsWith("data.json"), "AI account SID and phone identifiers");
        var network = Ask(At(@"\\PRIVATE-SERVER\PRIVATE-SHARE\Games\Game title", "assets.bundle"));
        Check(network.SanitizedPath == @"\\server\share\Games\Game title\assets.bundle", "AI anonymizes network host/share without discarding software location");
        var extended = Ask(At(@"\\?\UNC\PRIVATE-HOST\PRIVATE-SHARE\Cache", "Thumbs.db"));
        Check(extended.SanitizedPath == @"\\?\UNC\server\share\Cache\Thumbs.db", "AI extended network path");
        var profile = Ask(At(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Profile 3", "History"));
        Check(profile.SanitizedPath.EndsWith(@"User Data\profile\History"), "AI browser profile identifier");
        var folder = Ask(new() { Name = @"C:\Users\Іван\Documents\Personal project", IsDirectory = true });
        Check(!folder.SanitizedPath.Contains("Іван") && !folder.SanitizedPath.Contains("Personal project") && folder.Subject.Contains("private-folder"), "AI selected private folder and Unicode username");
        var longPath = Ask(At(@"D:\" + new string('a', 5000), "payload.modelformat"));
        Check(longPath.SanitizedPath.Length <= 1600 && longPath.SanitizedPath.EndsWith("payload.modelformat"), "AI bounded browser URL preserves file extension");
    }
}
