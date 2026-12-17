using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Eso.Studio.Services;

namespace Eso.Studio.Dialogs;

/// <summary>
/// 主界面与后台授权共用的状态窗口。它展示的是同一个进程内的轮询器，不是独立代理。
/// 关闭按钮只隐藏窗口；退出进程由 App 统一处理。
/// </summary>
public partial class BackgroundStatusWindow : Window
{
    public event Action? RefreshRequested;
    public event Action? OpenLogRequested;
    public event Action? OpenStudioRequested;
    public event Action? ExitRequested;

    private bool _allowClose;

    public BackgroundStatusWindow()
    {
        InitializeComponent();
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            Hide();
        };
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    public void UpdateStatus(
        AuthStatusSnapshot auth,
        bool driverRunning,
        bool driverInstalled,
        string logPath)
    {
        StatusImage.Source = LoadImage(driverRunning
            ? "eso-driver-running-256.png"
            : "eso-driver-stopped-256.png");
        SubtitleText.Text = driverRunning
            ? "后台授权正在运行 · 驱动已加载"
            : driverInstalled
                ? "后台授权正在运行 · 驱动已安装但未运行"
                : "后台授权正在运行 · 驱动未安装";
        DriverStateText.Text = driverRunning
            ? "运行中"
            : driverInstalled
                ? "已安装但未运行"
                : "未安装";
        DriverStateText.Foreground = driverRunning
            ? Brushes.LightGreen
            : Brushes.Goldenrod;
        DriverDescriptionText.Text = driverRunning
            ? "L2/L3 授权队列可用；读取保护请求会在这里弹出确认。"
            : "驱动未运行，L2/L3 授权队列不可用；Studio 仍会轮询控制设备，但不会收到新的待授权请求。";

        AgentStateText.Text = auth.IsRunning
            ? (auth.IsBusy ? "正在等待用户授权" : "轮询中 · 空闲")
            : "已停止";
        AgentStateText.Foreground = auth.IsRunning
            ? Brushes.LightGreen
            : Brushes.Goldenrod;
        AgentDetailText.Text =
            $"轮询：{(auth.IsRunning ? "运行中" : "已停止")} · {auth.DeviceCount} 个控制设备";
        LastText.Text = auth.LastRequestAt is null
            ? "最近：暂无授权记录"
            : $"最近：{auth.LastImage} · {auth.LastAccess} · {(string.IsNullOrEmpty(auth.LastDecision) ? "等待应答" : auth.LastDecision)}" +
              (auth.LastRemember ? " · 已记住" : "") +
              $" · {auth.LastRequestAt:HH:mm:ss}";
        CountText.Text =
            $"累计：请求 {auth.RequestCount} · 允许 {auth.AllowCount} · 拒绝 {auth.DenyCount}";
        LogPathText.Text = logPath;
    }

    private static BitmapImage LoadImage(string name)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri($"pack://application:,,,/Eso.Studio;component/Assets/{name}", UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void OnOpenLog(object sender, RoutedEventArgs e) => OpenLogRequested?.Invoke();
    private void OnOpenStudio(object sender, RoutedEventArgs e) => OpenStudioRequested?.Invoke();
    private void OnRefresh(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void OnExit(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();
}
