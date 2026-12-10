using System.Windows;
using System.Windows.Threading;

using Canopy.Core;

namespace Canopy.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var args = e.Args;
        if (args is ["--cpu-map", ..]) { GpuCushionRenderer.Disable(); args = args[1..]; }
        if (args.Length >= 3 && args[0] is "--render-check" or "--shading-check" or "--gamma-check")
        {
            try
            {
                if (args[0] == "--gamma-check") await GammaRenderCheck.RunAsync(args[1], args[2]);
                else if (args[0] == "--shading-check") await ShadowRenderCheck.RunAsync(args[1], args[2]);
                else
                {
                    var preview = new MainWindow(true);
                    await preview.RenderCheckAsync(args[1], args[2]);
                }
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(args[2] + ".error.txt", ex.ToString()); Shutdown(1); }
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (args.Length > 0)
        {
            if (args[0].EndsWith(".canopy", StringComparison.OrdinalIgnoreCase)) await window.LoadSnapshotPathAsync(args[0]);
            else await window.ScanPathAsync(args[0]);
        }
        else await window.RestoreLastLocationAsync();
    }
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDirectory);
            File.AppendAllText(Path.Combine(AppSettings.DataDirectory, "errors.log"), $"{DateTime.UtcNow:O}\n{e.Exception}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        MessageBox.Show(UiText.T("Операцію не вдалося завершити.\n\n") + e.Exception.Message, "Canopy", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
