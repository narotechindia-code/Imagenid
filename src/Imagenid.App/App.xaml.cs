using System.IO;
using Imagenid.App.Services;
using Imagenid.Core.Storage;
using Microsoft.UI.Xaml;

namespace Imagenid.App;

public partial class App : Application
{
    public static LocalDatabase Database { get; private set; } = null!;
    public static Window? MainAppWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        Database = new LocalDatabase(AppPaths.DatabasePath);

        var theme = Database.GetPreference("theme", "Dark");
        RequestedTheme = theme == "Light" ? ApplicationTheme.Light : ApplicationTheme.Dark;

        UnhandledException += (_, e) =>
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(AppPaths.LogsDir, "crash.log"),
                    $"[{DateTime.Now:O}] UI: {e.Exception}\n\n");
            }
            catch { }
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var win = new MainWindow(Program.StartupFilePath);
        MainAppWindow = win;
        win.Activate();
    }
}
