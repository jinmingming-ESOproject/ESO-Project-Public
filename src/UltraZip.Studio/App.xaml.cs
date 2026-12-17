using System.IO;
using System.Windows;

namespace UltraZip.Studio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show("UltraZip Studio 遇到未处理的错误：\n" + args.Exception.Message, "UltraZip Studio",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        string? startupZip = null;
        string? startupSource = null;
        string? shotsDir = null;
        string? reportZip = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            string a = e.Args[i];
            if (a == "--source" && i + 1 < e.Args.Length)
            {
                startupSource = e.Args[++i];
            }
            else if (a == "--shots" && i + 1 < e.Args.Length)
            {
                shotsDir = e.Args[++i];
            }
            else if (a == "--report" && i + 1 < e.Args.Length)
            {
                reportZip = e.Args[++i];
            }
            else if (a.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(a))
            {
                startupZip = a;
            }
        }

        var win = new MainWindow(startupZip, startupSource, shotsDir, reportZip);
        MainWindow = win;
        win.Show();
    }
}