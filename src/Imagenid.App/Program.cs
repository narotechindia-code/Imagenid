using System.IO;
using System.Runtime.InteropServices;
using Imagenid.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Imagenid.App;

public static class Program
{
    public static string? StartupFilePath { get; private set; }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && File.Exists(args[0]))
            StartupFilePath = Path.GetFullPath(args[0]);

        WinRT.ComWrappersSupport.InitializeComWrappers();

        try
        {
            Application.Start(new ApplicationInitializationCallback(OnAppInit));
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(AppPaths.LogsDir, "crash.log"),
                    $"[{DateTime.Now:O}] FATAL: {ex}\n\n");
            }
            catch { }
            MessageBoxW(IntPtr.Zero, $"Imagenid encountered a startup error:\n\n{ex.Message}", "Imagenid Error", 0x10);
        }
    }

    private static void OnAppInit(ApplicationInitializationCallbackParams p)
    {
        var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
        SynchronizationContext.SetSynchronizationContext(context);
        _ = new App();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
