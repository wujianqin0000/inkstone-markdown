using System.IO;
using System.Windows;

namespace Inkstone;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--runtime-probe")) { Shutdown(0); return; }
        base.OnStartup(e);
        DispatcherUnhandledException += (_, a) => {
            try { Directory.CreateDirectory(Paths.UserData); File.AppendAllText(Path.Combine(Paths.UserData, "error.log"), $"{DateTime.Now:O} {a.Exception}\n"); } catch { }
            MessageBox.Show("操作未完成：" + a.Exception.Message, "墨阅 Markdown", MessageBoxButton.OK, MessageBoxImage.Error); a.Handled = true;
        };
        var window = new MainWindow(e.Args); MainWindow = window; window.Show();
    }
}

public static class Paths
{
    public static string UserData => Environment.GetEnvironmentVariable("INKSTONE_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inkstone", "Data");
    public static string Web => Path.Combine(AppContext.BaseDirectory, "Web");
    public static string Pandoc => Path.Combine(AppContext.BaseDirectory, "Tools", "pandoc", "pandoc.exe");
}
