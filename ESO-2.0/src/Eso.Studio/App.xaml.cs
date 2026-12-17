using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Eso.Studio.Dialogs;
using Eso.Studio.Services;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Eso.Studio;

public partial class App : Application
{
    private Mutex? _authMutex;
    private EsoAuthService? _authService;
    private MainWindow? _mainWindow;
    private WinForms.NotifyIcon? _tray;
    private DispatcherTimer? _statusTimer;
    private BackgroundStatusWindow? _statusWindow;
    private Drawing.Icon? _runningIcon;
    private Drawing.Icon? _stoppedIcon;
    private bool _lastDriverRunning;
    private bool _allowExit;
    private bool _trayHintShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) => LogStartupError("DispatcherUnhandledException", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogStartupError("AppDomain.UnhandledException", args.ExceptionObject as Exception);

        try
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // 登录任务的无窗口模式：必须在创建 MainWindow、托盘和授权代理之前退出。
            // 放到线程池执行，避免 AttachAsync 里的 WPF 同步上下文续体与阻塞等待互锁。
            if (PersistentMountRunner.IsMode(e.Args))
            {
                LogLifecycle("persist-mount startup");
                int exitCode;
                try
                {
                    exitCode = Task.Run(PersistentMountRunner.Run).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    LogStartupError("PersistentMountRunner", ex);
                    exitCode = 9;
                }
                Shutdown(exitCode);
                return;
            }

            LogLifecycle("startup");
            UiLanguage.Initialize();
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => UiLanguage.Localize((DependencyObject)sender)));
            UiLanguage.StartAutoLocalize();
            var startupPath = e.Args.Length > 0 ? e.Args[0] : null;
            var window = new MainWindow(startupPath);
            _mainWindow = window;
            MainWindow = window;
            window.Closed += (_, _) =>
            {
                LogLifecycle("main window closed");
                if (!_allowExit) ExitApplication(confirm: false);
            };
            window.Show();

            try
            {
                _authMutex = new Mutex(true, @"Local\EsoStudioAuthAgent", out bool createdNew);
                if (createdNew)
                {
                    _authService = new EsoAuthService(window);
                    _authService.Start();
                    InitializeTray();
                }
                else
                {
                    _authMutex.Dispose();
                    _authMutex = null;
                }
            }
            catch (Exception ex)
            {
                // 授权代理失败不能阻止 Studio 主界面启动。
                LogStartupError("AuthService", ex);
            }
        }
        catch (Exception ex)
        {
            LogStartupError("OnStartup", ex);
            UiMessageBox.Show("ESO Studio 启动失败：" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>主窗口尝试缩到托盘。只有本进程持有授权轮询器且驱动在运行时才启用。</summary>
    public bool TryHideMainWindowToTray(Window window)
    {
        bool driverRunning = EsoKernelDriver.IsRunning();
        LogLifecycle($"try-hide tray={_tray is not null} auth={_authService is not null} driver={driverRunning} allowExit={_allowExit}");
        if (_allowExit || Environment.HasShutdownStarted) return false;
        if (_tray is null || _authService is null || !driverRunning) return false;
        window.Hide();
        ShowTrayHintOnce();
        LogLifecycle("hidden to tray");
        return true;
    }

    public void ShowStudio()
    {
        if (_mainWindow is null) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ShowBackgroundStatus()
    {
        if (_authService is null)
        {
            UiMessageBox.Show("后台授权没有在这个 Studio 实例中运行（可能是第二个实例，或授权轮询启动失败）。",
                "ESO 后台保护", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_statusWindow is null)
        {
            _statusWindow = new BackgroundStatusWindow();
            _statusWindow.RefreshRequested += RefreshStatus;
            _statusWindow.OpenLogRequested += OpenAuthLog;
            _statusWindow.OpenStudioRequested += ShowStudio;
            _statusWindow.ExitRequested += () => ExitApplication();
        }

        RefreshStatus();
        _statusWindow.ShowInTaskbar = true;
        _statusWindow.Show();
        if (_statusWindow.WindowState == WindowState.Minimized)
            _statusWindow.WindowState = WindowState.Normal;
        _statusWindow.Activate();
    }

    private void InitializeTray()
    {
        _runningIcon = LoadIcon("eso-driver-running.ico");
        _stoppedIcon = LoadIcon("eso-driver-stopped.ico");

        _tray = new WinForms.NotifyIcon
        {
            Icon = _stoppedIcon ?? Drawing.SystemIcons.Shield,
            Text = "ESO Studio · 后台授权",
            Visible = true,
        };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("打开 ESO Studio", null, (_, _) => ShowStudio());
        menu.Items.Add("后台状态", null, (_, _) => ShowBackgroundStatus());
        menu.Items.Add("刷新驱动状态", null, (_, _) => RefreshStatus());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出 ESO Studio", null, (_, _) => ExitApplication());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowStudio();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _statusTimer.Tick += (_, _) => RefreshStatus();
        _statusTimer.Start();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (_authService is null) return;
        try
        {
            bool running = EsoKernelDriver.IsRunning();
            bool installed = EsoKernelDriver.IsInstalled();
            if (running != _lastDriverRunning || _tray?.Icon is null)
            {
                _lastDriverRunning = running;
                UpdateTrayIcon(running);
            }
            if (_tray is not null)
            {
                _tray.Text = running
                    ? "ESO Studio · 后台授权 · 驱动运行中"
                    : "ESO Studio · 后台授权 · 驱动未运行";
            }
            _statusWindow?.UpdateStatus(_authService.Snapshot(), running, installed, _authService.LogPath);
        }
        catch
        {
            // 状态查询失败不能结束后台授权；窗口保留上一次状态。
        }
    }

    private void UpdateTrayIcon(bool running)
    {
        if (_tray is null) return;
        _tray.Icon = running
            ? (_runningIcon ?? Drawing.SystemIcons.Shield)
            : (_stoppedIcon ?? Drawing.SystemIcons.Shield);
    }

    private void ShowTrayHintOnce()
    {
        if (_trayHintShown || _tray is null) return;
        _trayHintShown = true;
        try
        {
            _tray.ShowBalloonTip(
                3000,
                "ESO Studio 仍在后台运行",
                "EsoXtsDisk 正在运行。关闭主窗口后，读取保护授权仍会在托盘中处理。要完全退出，请使用托盘菜单。",
                WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    private void OpenAuthLog()
    {
        if (_authService is null) return;
        try
        {
            if (File.Exists(_authService.LogPath))
                Process.Start(new ProcessStartInfo(_authService.LogPath) { UseShellExecute = true });
            else
                WinForms.MessageBox.Show("日志文件还不存在：\n" + _authService.LogPath,
                    "ESO 后台保护", WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            WinForms.MessageBox.Show("无法打开日志：\n" + ex.Message,
                "ESO 后台保护", WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Warning);
        }
    }

    private void ExitApplication(bool confirm = true)
    {
        if (_allowExit) return;
        if (confirm && WinForms.MessageBox.Show(
                "退出 ESO Studio 后，后台授权将不再处理待授权请求。确定退出吗？",
                "退出 ESO Studio",
                WinForms.MessageBoxButtons.YesNo,
                WinForms.MessageBoxIcon.Warning) != WinForms.DialogResult.Yes)
            return;

        LogLifecycle("exit application");
        _allowExit = true;
        _statusWindow?.ForceClose();
        _statusWindow = null;
        if (_tray is not null)
            _tray.Visible = false;
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _allowExit = true;
        base.OnSessionEnding(e);
    }

    private static Drawing.Icon? LoadIcon(string name)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/Eso.Studio;component/Assets/{name}", UriKind.Absolute);
            using var stream = GetResourceStream(uri)?.Stream;
            return stream is null ? null : new Drawing.Icon(stream);
        }
        catch
        {
            return null;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        UiLanguage.StopAutoLocalize();
        _statusTimer?.Stop();
        _statusTimer = null;
        _authService?.Stop();
        _authMutex?.Dispose();
        _authMutex = null;
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        _runningIcon?.Dispose();
        _stoppedIcon?.Dispose();
        base.OnExit(e);
    }

    internal static void LogLifecycle(string message)
    {
        try
        {
            Services.EsoStudioPaths.EnsureLogDirectory();
            var path = Path.Combine(Services.EsoStudioPaths.LogDirectory, "lifecycle.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Move(path, path + ".1", overwrite: true);
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 生命周期日志失败不能影响窗口关闭或托盘。
        }
    }

    private static void LogStartupError(string stage, Exception? ex)
    {
        try
        {
            Services.EsoStudioPaths.EnsureLogDirectory();
            var path = Services.EsoStudioPaths.StartupLogFile;
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {stage}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(path, text);
        }
        catch
        {
            // 日志写入失败不能掩盖原始启动错误。
        }
    }
}
