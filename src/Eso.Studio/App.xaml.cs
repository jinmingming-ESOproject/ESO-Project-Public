using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Eso.Studio.Dialogs;
using Eso.Studio.Services;

namespace Eso.Studio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) => LogStartupError("DispatcherUnhandledException", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogStartupError("AppDomain.UnhandledException", args.ExceptionObject as Exception);

        try
        {
            base.OnStartup(e);
            UiLanguage.Initialize();
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => UiLanguage.Localize((DependencyObject)sender)));
            UiLanguage.StartAutoLocalize();
            var startupPath = e.Args.Length > 0 ? e.Args[0] : null;
            var window = new MainWindow(startupPath);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            LogStartupError("OnStartup", ex);
            UiMessageBox.Show("ESO Studio 启动失败：" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        UiLanguage.StopAutoLocalize();
        base.OnExit(e);
    }

    internal static void LogLifecycle(string message)
    {
        try
        {
            EsoStudioPaths.EnsureLogDirectory();
            var path = Path.Combine(EsoStudioPaths.LogDirectory, "lifecycle.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Move(path, path + ".1", overwrite: true);
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 生命周期日志失败不能影响窗口关闭。
        }
    }

    private static void LogStartupError(string stage, Exception? ex)
    {
        try
        {
            EsoStudioPaths.EnsureLogDirectory();
            var path = EsoStudioPaths.StartupLogFile;
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {stage}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(path, text);
        }
        catch
        {
            // 日志写入失败不能掩盖原始启动错误。
        }
    }
}