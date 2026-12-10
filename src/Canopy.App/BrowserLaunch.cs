using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Canopy.App;

internal static class BrowserLaunch
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static void OpenChatGpt(Uri url)
    {
        var info = CreateStartInfo(url);
        try { Process.Start(info); }
        catch (Exception ex) when (!info.UseShellExecute && ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
    }

    internal static ProcessStartInfo CreateStartInfo(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || url.Host != "chatgpt.com" || url.AbsolutePath != "/" ||
            url.UserInfo.Length != 0 || !url.IsDefaultPort)
            throw new ArgumentException("Only the public ChatGPT website is allowed.", nameof(url));
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            string progId = choice?.GetValue("ProgId") as string ?? "";
            using var key = Registry.ClassesRoot.OpenSubKey(progId + @"\shell\open\command");
            string? command = key?.GetValue(null) as string;
            var info = ForRegisteredBrowser(url, progId, command);
            if (info is not null && File.Exists(info.FileName)) return info;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true };
    }

    internal static ProcessStartInfo? ForRegisteredBrowser(Uri url, string progId, string? command)
    {
        bool firefox = progId.StartsWith("FirefoxURL", StringComparison.OrdinalIgnoreCase);
        bool chromium = new[] { "ChromeHTML", "MSEdgeHTM", "Opera", "BraveHTML", "VivaldiHTM", "YandexHTML" }
            .Any(prefix => progId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if ((!firefox && !chromium) || string.IsNullOrWhiteSpace(command)) return null;
        IntPtr argv = CommandLineToArgvW(command, out int count);
        if (argv == IntPtr.Zero) return null;
        string? executable;
        try { executable = count > 0 ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv)) : null; }
        finally { LocalFree(argv); }
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable)) return null;
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        info.ArgumentList.Add(firefox ? "-new-window" : "--new-window");
        info.ArgumentList.Add(url.AbsoluteUri);
        return info;
    }
}
