using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using Canopy.Core;
using Microsoft.Win32;

namespace Canopy.App;

internal static class WindowsTheme
{
    internal static bool IsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return true; }
    }
    internal static bool Resolve(string? theme, bool systemLight) => theme switch { "light" => true, "dark" => false, _ => systemLight };
}

public partial class MainWindow
{
    internal static void UpdateTitleBar(Window window, bool light)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = light ? 0 : 1; DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }
    private Func<bool> readWindowsLightTheme = WindowsTheme.IsLight;
    private Task themeChangeTask = Task.CompletedTask;
    private void RefreshThemeButton()
    {
        string mode = settings.Theme ?? "auto";
        string label = mode switch { "light" => "Світла", "dark" => "Темна", _ => "Авто (Windows)" };
        string next = mode switch { "light" => "Темна", "dark" => "Авто (Windows)", _ => "Світла" };
        ThemeButton.ToolTip = UiText.F("Тема: {0}\nНатисніть, щоб увімкнути: {1}", UiText.T(label), UiText.T(next));
        AutomationProperties.SetName(ThemeButton, UiText.F("Тема: {0}", UiText.T(label)));
        ThemeIcon.Data = Geometry.Parse(mode switch
        {
            "light" => "M8,4 A4,4 0 1 1 8,12 A4,4 0 1 1 8,4 M8,0 L8,2 M8,14 L8,16 M0,8 L2,8 M14,8 L16,8 M2,2 L3.5,3.5 M12.5,12.5 L14,14 M2,14 L3.5,12.5 M12.5,3.5 L14,2",
            "dark" => "M11,1 A7,7 0 1 0 15,11 A7,7 0 0 1 11,1 Z",
            _ => "M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 M8,1 L8,15"
        });
        ThemeAutoFill.Visibility = mode == "auto" ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void Theme_Click(object sender, RoutedEventArgs e)
    {
        string next = settings.Theme switch { "light" => "dark", "dark" => "auto", _ => "light" };
        try { await (themeChangeTask = ChangeThemeAsync(next)); }
        catch (Exception ex) { ShowError(ex); }
    }
    private async Task ChangeThemeAsync(string theme)
    {
        settings.Theme = theme; ApplyTheme(); SaveSettings();
        if (!backgroundStopped) { if (scanning) await ShowProgressAsync(force: true); else await DrawMapAsync(); }
    }
    private void WindowsThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (closing || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (closing || settings.Theme != "auto") return;
            try { await (themeChangeTask = RefreshWindowsThemeAsync()); } catch (Exception ex) { ShowError(ex); }
        }));
    }
    private async Task RefreshWindowsThemeAsync()
    {
        if (settings.Theme != "auto" || settings.LightTheme == readWindowsLightTheme()) return;
        await ChangeThemeAsync("auto");
    }
}
